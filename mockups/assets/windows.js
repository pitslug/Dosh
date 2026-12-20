/* Dosh mock-ups: the Accounts (owner, 17 December 2026), Categories, Income and Payees windows (owner, 2 December 2026).
   They were sections of Budget settings. Each is now a window over whatever page is open, opened from the budget menu.
   About 90% of the main window's height and half its width, at least 720 px (?wide makes it 70%). It closes only by Done,
   the X in its corner, or Escape; a click outside does nothing. It has no address and no back button: the query flags
   below are the mock-up's way of reaching a state, nothing more. Everything inside saves as it is changed (a rename on
   Enter or on leaving the box, Hide at once); Delete, Merge and removing a payee's name still ask first, inside the window.

   Query flags, on any page that loads this file (budget.html, register.html, budget-settings.html):
     ?window=accounts | categories | income | payees    open that window
     &wide                                   the 70% width
     &at=<category id>                       Categories scrolled to that category, marked (the row menu's Edit categories)
     &move=<category id>                     Categories with Move to open for that category or line item
     &merge=<category id>[&into=<id>]        Categories with Merge into… open for that category, or its question with into
     &emptygroup                             Categories with an empty group, whose Delete is offered
     &refused=items | money | name | hidden  Categories showing a refusal (see refusedState below)
     &ask=add | move | refused               Categories asking for a name for what is there (see askState below)
     &payee=<payee id>                       Payees with that payee chosen (p1 to p8)
   Every refusal's words are the invented server's; the client does not judge them first. Invented data only. */
(() => {
  const W = { open: null, wide: false, back: null };
  const TITLES = { accounts: 'Accounts', categories: 'Categories', income: 'Income', payees: 'Payees' };
  const XICON = '<svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true"><path d="M3.5 3.5l9 9M12.5 3.5l-9 9" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round"/></svg>';
  const pageRefresh = () => { if (typeof window.pageRefresh === 'function') window.pageRefresh(); };
  /* The windows use the "i" tip (assets/infotip.js): loaded here for a page that does not link it itself. */
  if (!document.querySelector('script[src$="infotip.js"]')) { const s = document.createElement('script'); s.src = 'assets/infotip.js'; document.head.appendChild(s); }
  /* The "i" that opens a short explanation (assets/infotip.js; src/web/src/ui/InfoTip.tsx). */
  const infoTip = (id, label, parts) => `<button type="button" class="infotip" aria-label="${label}" title="${label}" aria-expanded="false" aria-controls="tip-${id}"><svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><circle cx="8" cy="8" r="6.6" fill="none" stroke="currentColor" stroke-width="1.4"/><path d="M8 7.2v4.3" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/><circle cx="8" cy="4.9" r="1" fill="currentColor"/></svg></button><span class="infotip-pop" id="tip-${id}" hidden>${parts.map(p => `<span>${p}</span>`).join('')}</span>`;
  window.infoTip = infoTip;

  /* ================= Categories ================= */
  /* rename: the id being renamed (group or category), draft its text. err: { at, text } a refusal under row `at` (an id,
     or 'add:<group id>', 'additem:<category id>', 'grp-add'). adds: what is typed in each add box. found: the row the
     budget page's Edit categories came to. move: Move to, open for a category: { id, q, active }. ask: Name what is there,
     asked in place of a refusal: { at, parent, draft, item } (at: the add box's key or the moved row's id; item: the
     category being moved, or null when a line item is being added). merge: Merge into…, open for a category: { id, q, active }.
     mergeAsk: the merge's question in the row, { id, into, preview } (the invented server's counts). gconfirm: the empty group whose
     Delete is asking. */
  const C = { rename: null, draft: '', confirm: null, addingTo: null, err: null, adds: {}, found: null, move: null, ask: null, hide: null,
    merge: null, mergeAsk: null, gconfirm: null };
  const groupOf = id => GROUPS.find(g => g.items.some(c => c.id === id || (c.children || []).some(k => k.id === id)));
  const parentOf = id => { for (const g of GROUPS) for (const c of g.items) if ((c.children || []).some(k => k.id === id)) return c; return null; };
  function place(id) {
    for (const g of GROUPS) {
      const i = g.items.findIndex(c => c.id === id); if (i >= 0) return { list: g.items, i };
      for (const c of g.items) { const k = (c.children || []).findIndex(x => x.id === id); if (k >= 0) return { list: c.children, i: k }; }
    }
  }
  const errHtml = at => C.err && C.err.at === at ? `<p class="err" role="alert" id="cw-err">${esc(C.err.text)}</p>` : '';
  const invalid = at => C.err && C.err.at === at ? ' aria-invalid="true" aria-describedby="cw-err"' : '';

  function nameBox(it, label) {
    return `<span class="mname"><input id="cw-rename" data-cw-rename="${it.id}" aria-label="${esc(label)}" value="${esc(C.draft)}" autocomplete="off"${invalid(it.id)}></span>`;
  }
  function catLine(it, list, i, child) {
    const payment = it.kind === 'system';
    const name = C.rename === it.id ? nameBox(it, `New name for ${it.name}`) : `<span class="mname">${esc(it.name)}</span>`;
    const acts = C.confirm === it.id
      ? `<span role="alert">Delete ${esc(it.name)}?</span><button type="button" class="btn sm" data-w="cat-delete" data-id="${it.id}">Yes, delete</button><button type="button" class="btn ghost sm" data-w="cat-keep" data-id="${it.id}">Cancel</button>`
      : C.mergeAsk && C.mergeAsk.id === it.id
      ? `<span role="alert">${mergeWords(it, find(C.mergeAsk.into), C.mergeAsk.preview)}</span><button type="button" class="btn sm" data-w="cat-merge" data-id="${it.id}">Yes, merge</button><button type="button" class="btn ghost sm" data-w="cat-mergekeep" data-id="${it.id}">Cancel</button>`
      : C.hide && C.hide.id === it.id
      ? `<span role="alert">${C.hide.cents ? `${esc(it.name)} holds ${fmt(C.hide.cents)}.` : `${esc(it.name)} holds nothing this month.`}${C.hide.later ? ` Later months' ${fmt(C.hide.later)} goes back to Unallocated too.` : ''}</span><button type="button" class="btn sm" data-w="cat-return" data-id="${it.id}">Return to Unallocated, then hide</button><button type="button" class="btn ghost sm" data-w="cat-hidekeep" data-id="${it.id}">Cancel</button>`
      : `<button type="button" class="btn ghost sm" aria-label="Move ${esc(it.name)} up" data-w="cat-up" data-id="${it.id}" ${i === 0 ? 'aria-disabled="true"' : ''}>↑</button>
         <button type="button" class="btn ghost sm" aria-label="Move ${esc(it.name)} down" data-w="cat-down" data-id="${it.id}" ${i === list.length - 1 ? 'aria-disabled="true"' : ''}>↓</button>
         <button type="button" class="btn ghost sm" aria-label="Rename ${esc(it.name)}" data-w="rename" data-id="${it.id}">Rename</button>
         <button type="button" class="btn ghost sm" aria-label="${it.hidden ? 'Show' : 'Hide'} ${esc(it.name)}" data-w="cat-hide" data-id="${it.id}">${it.hidden ? 'Show' : 'Hide'}</button>
         ${!child && !payment ? `<button type="button" class="btn ghost sm" aria-label="Add a line item to ${esc(it.name)}" data-w="cat-additem" data-id="${it.id}">+ Line item</button>` : ''}
         <button type="button" class="btn ghost sm" aria-label="Move ${esc(it.name)} to another group or category" aria-haspopup="dialog" aria-expanded="${C.move?.id === it.id}" data-w="moveto" data-id="${it.id}">Move to…</button>
         ${!payment && !(it.children && it.children.length) ? `<button type="button" class="btn ghost sm" aria-label="Merge ${esc(it.name)} into another category" aria-haspopup="dialog" aria-expanded="${C.merge?.id === it.id}" data-w="mergeinto" data-id="${it.id}">Merge into…</button>` : ''}
         <button type="button" class="btn ghost sm" aria-label="Delete ${esc(it.name)}" data-w="cat-ask" data-id="${it.id}">Delete</button>`;
    return `<li class="mrow${child ? ' child' : ''}${it.hidden ? ' hidden' : ''}${C.found === it.id ? ' found' : ''}" id="cw-row-${it.id}" tabindex="-1">${name}${it.hidden ? '<small>hidden</small>' : ''}${payment ? '<small>payment category</small>' : ''}<span class="acts">${acts}</span>${C.ask && C.ask.at === it.id ? askLine() : errHtml(it.id)}</li>`;
  }
  /* Name what is there (owner, 2 December 2026): the server refused a line item under a category with history, with the
     code category_has_history, so the window asks for a name for a line item to hold it, in the refusal's place, and sends
     the same request again with holdExistingAs. Enter or Name it sends; Escape or Cancel puts back what was there. */
  function askLine() {
    const a = C.ask;
    return `<form class="addline" data-cw-form="ask"><p class="ask" id="cw-ask-q">${esc(a.parent.name)} already has transactions, allocations or a need. Name a line item to hold them.</p>
      <input id="cw-hold" aria-label="Name for what is in ${esc(a.parent.name)}" aria-describedby="cw-ask-q" value="${esc(a.draft)}" autocomplete="off"${invalid('ask')}>
      <button type="submit" class="btn ghost">Name it</button><button type="button" class="btn ghost" data-w="ask-cancel">Cancel</button>${errHtml('ask')}</form>`;
  }
  function addLine(key, label, form, id, focus) {
    return `<form class="addline" data-cw-form="${form}" data-id="${id || ''}"><input aria-label="${esc(label)}" placeholder="${esc(label)}" data-cw-add="${key}" value="${esc(C.adds[key] || '')}" autocomplete="off"${invalid(key)}${focus ? ' data-autofocus="1"' : ''}>
      <button type="submit" class="btn ghost">Add</button>${form === 'cat-additem' ? `<button type="button" class="btn ghost" data-w="additem-cancel">Cancel</button>` : ''}${errHtml(key)}</form>`;
  }
  function catBody() {
    const groups = GROUPS.map((g, gi) => `<div class="mgroup" role="group" aria-label="Group ${esc(g.name)}" id="cw-grp-${g.id}">
      <div class="mrow head">${C.rename === g.id ? nameBox(g, `New name for ${g.name}`) : `<span class="mname">${esc(g.name)}</span>`}
        <span class="acts"><button type="button" class="btn ghost sm" aria-label="Move group ${esc(g.name)} up" data-w="grp-up" data-id="${g.id}" ${gi === 0 ? 'aria-disabled="true"' : ''}>↑</button>
          <button type="button" class="btn ghost sm" aria-label="Move group ${esc(g.name)} down" data-w="grp-down" data-id="${g.id}" ${gi === GROUPS.length - 1 ? 'aria-disabled="true"' : ''}>↓</button>
          <button type="button" class="btn ghost sm" aria-label="Rename group ${esc(g.name)}" data-w="rename" data-id="${g.id}">Rename</button>${groupDeleteHtml(g)}</span>${errHtml(g.id)}</div>
      <ul>${g.items.map((c, ci) => `<li class="mcat"><ul>${catLine(c, g.items, ci)}${(c.children || []).map((k, ki) => catLine(k, c.children, ki, true)).join('')}</ul>
        ${C.ask && C.ask.at === 'additem:' + c.id ? askLine() : C.addingTo === c.id ? addLine('additem:' + c.id, `New line item in ${c.name}`, 'cat-additem', c.id, true) : ''}</li>`).join('')}</ul>
      ${addLine('add:' + g.id, `New category in ${g.name}`, 'cat-add', g.id)}</div>`).join('');
    return `<p class="note">Money goes to a category, or to its line items if it has any.${infoTip('hiding', 'About hiding categories', ['Hidden categories leave the budget page and its totals.', 'Show brings one back, as does Hidden under the budget table.'])}</p>
      ${groups}${addLine('grp-add', 'New group, such as Bills or Living', 'grp-add')}`;
  }

  /* Delete on a group (owner, 4 December 2026): offered only while it holds no category at all, hidden ones included, and never
     on the card and loan payment group; it asks first, as a category's Delete does. */
  function groupDeleteHtml(g) {
    if (g.items.length || g.system) return '';
    return C.gconfirm === g.id
      ? `<span role="alert">Delete ${esc(g.name)}?</span><button type="button" class="btn sm" data-w="grp-delete" data-id="${g.id}">Yes, delete</button><button type="button" class="btn ghost sm" data-w="grp-keep" data-id="${g.id}">Cancel</button>`
      : `<button type="button" class="btn ghost sm" aria-label="Delete group ${esc(g.name)}" data-w="grp-ask" data-id="${g.id}">Delete</button>`;
  }

  /* Merge into… (owner, 4 December 2026): every category that takes money (a category with no line items, or a line item) by its
     full name, the category itself left out; a hidden one is marked, and the server says why it cannot be chosen. Choosing one
     asks first in the row with the server's counts (its preview): what moves, how much of it is reconciled (it stays reconciled),
     what becomes of the need, and that it cannot be undone. Merge sends it; Keep or Escape puts the row back. */
  const fullName = (g, c, parent) => c.kind === 'system' ? c.name : [g.name, parent && parent.name, c.name].filter(Boolean).join(': ');
  function mergeChoices(id) {
    const out = [];
    for (const g of GROUPS) for (const c of g.items) {
      if (c.children && c.children.length) { for (const k of c.children) if (k.id !== id) out.push({ g, c: k, label: fullName(g, k, c) }); }
      else if (c.id !== id) out.push({ g, c, label: fullName(g, c) });
    }
    const q = C.merge.q.trim().toLowerCase();
    return q ? out.filter(x => x.label.toLowerCase().includes(q)) : out;
  }
  function mergeToHtml() {
    if (!C.merge) return '';
    const it = find(C.merge.id), list = mergeChoices(it.id), active = Math.min(C.merge.active, list.length - 1);
    return `<div class="pop list moveto mergeto" role="dialog" aria-label="Merge ${esc(it.name)} into" style="visibility:hidden">
      <div class="pfind"><input id="mg-q" role="combobox" aria-expanded="true" aria-controls="mg-l" aria-activedescendant="${active >= 0 ? 'mg-o' + active : ''}" aria-label="Merge ${esc(it.name)} into" placeholder="Type to find a category" value="${esc(C.merge.q)}" autocomplete="off"></div>
      <div class="pscroll"><div class="pnote" role="presentation">Moves its transactions and allocations there, then deletes it.</div>
        <div id="mg-l" role="listbox" aria-label="Categories">${list.map((x, i) => `<div class="opt in1" role="option" id="mg-o${i}" data-mg="${i}" aria-selected="${i === active}"><span>${esc(x.label)}</span>${x.c.hidden ? '<span class="pwhat">hidden</span>' : ''}</div>`).join('')
          || '<div class="pnote" role="presentation">Nothing matches.</div>'}</div></div></div>`;
  }
  function placeMergeTo(m) {
    const box = $('.mergeto', m); if (!box) return;
    const b = $(`[data-w="mergeinto"][data-id="${C.merge.id}"]`, m); if (!b) { C.merge = null; box.remove(); return; }
    const r = b.getBoundingClientRect(), h = box.offsetHeight, w = box.offsetWidth;
    box.style.left = Math.max(8, Math.min(r.right - w, innerWidth - w - 8)) + 'px';
    box.style.top = (r.bottom + 4 + h > innerHeight - 8 ? Math.max(8, r.top - 4 - h) : r.bottom + 4) + 'px';
    box.style.visibility = '';
    const sel = $('.mergeto [aria-selected="true"]', m); if (sel) sel.scrollIntoView({ block: 'nearest' });
  }
  /* The invented server's preview: the counts it gives and what becomes of the need, or its refusal (CategoryMerge's order). */
  function mergePreview(it, into) {
    if (into.hidden) return { refused: `${into.name} is hidden. Show it before merging into it.` };
    if (into.kind === 'system' && it.cardSpent) return { refused: `${it.cardSpent} transactions in ${it.name} cannot move to ${into.name}: ${into.name} is a payment category. Spending on a card must use a normal category.` };
    const transactions = it.txns ?? (it.spent ? 4 : 0), reconciled = it.reconciled ?? (it.spent ? 1 : 0), months = it.allocated || it.available ? 3 : 0;
    const need = !it.need ? 'none' : into.kind === 'system' && into.id === 'cardpay' ? 'targetTakesNone'
      /* A need by a date that does not repeat never moves onto a loan's repayment, which takes a need but never a one-off. */
      : it.needOnce && into.kind === 'system' && into.id !== 'cardpay' ? 'targetTakesNoOneOff' : into.need ? 'targetKeepsOwn' : 'moves';
    return { transactions, reconciled, months, need };
  }
  const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;
  /* The question, from the server's counts only. */
  function mergeWords(it, into, p) {
    const moves = [p.transactions && plural(p.transactions, 'transaction', 'transactions'), p.months && `the allocations of ${plural(p.months, 'month', 'months')}`].filter(Boolean);
    const joined = moves.join(' and ');
    const verb = moves.length === 1 && p.transactions === 1 ? 'moves' : 'move';
    const what = moves.length ? `${joined.charAt(0).toUpperCase()}${joined.slice(1)} ${verb} to ${esc(into.name)}.` : `${esc(it.name)} holds no transactions or allocations.`;
    const rec = p.reconciled ? ` ${p.reconciled === 1 ? '1 of the transactions is reconciled and stays' : `${p.reconciled} of the transactions are reconciled and stay`} reconciled.` : '';
    const need = p.need === 'moves' ? ` Its need moves to ${esc(into.name)}.` : p.need === 'targetKeepsOwn' ? ` Its need is removed: ${esc(into.name)} keeps its own.` : p.need === 'targetTakesNone' ? ` Its need is removed: ${esc(into.name)} takes no need.`
      : p.need === 'targetTakesNoOneOff' ? ` Its need is removed: ${esc(into.name)} is a loan's repayment, which repeats, so it takes no need that does not repeat.` : '';
    return `Merge ${esc(it.name)} into ${esc(into.name)}? ${what}${rec}${need} ${esc(it.name)} is then deleted. This cannot be undone.`;
  }
  function doMergeChoice(i) {
    const it = find(C.merge.id), x = mergeChoices(it.id)[i]; if (!x) return '#mg-q';
    C.merge = null;
    const p = mergePreview(it, x.c);
    if (p.refused) { C.err = { at: it.id, text: p.refused }; return `[data-w="mergeinto"][data-id="${it.id}"]`; }
    C.err = null; C.mergeAsk = { id: it.id, into: x.c.id, preview: p };
    return `[data-w="cat-merge"][data-id="${it.id}"]`;
  }
  /* The merge: everything moves to the target, and the category is deleted. */
  function doMerge(id) {
    const it = find(id), into = find(C.mergeAsk.into), p = place(id), parent = parentOf(id); C.mergeAsk = null;
    into.allocated += it.allocated; into.spent += it.spent; into.available += it.available;
    p.list.splice(p.i, 1); if (parent && !parent.children.length) delete parent.children;
    C.found = into.id; toast(`${it.name} merged into ${into.name}`); pageRefresh();
    return `#cw-row-${into.id}`;
  }

  /* Move to: every group, then each of its categories as "Group: Category", in the budget's order. The category itself and
     its own line items are left out; the place it is in now is shown, marked "here now", and cannot be chosen. Nothing
     else is left out, because what may hold line items is the server's to say. */
  function moveChoices(id) {
    const it = find(id), g0 = groupOf(id), p0 = parentOf(id), out = [];
    for (const g of GROUPS) {
      out.push({ kind: 'group', g, label: g.name, here: g === g0 && !p0 });
      for (const c of g.items) if (c.id !== id && !(it.children || []).includes(c)) out.push({ kind: 'cat', g, c, label: `${g.name}: ${c.name}`, here: c === p0 });
    }
    const q = C.move.q.trim().toLowerCase();
    return q ? out.filter(x => x.label.toLowerCase().includes(q)) : out;
  }
  const firstFree = () => Math.max(0, moveChoices(C.move.id).findIndex(x => !x.here));
  function moveToHtml() {
    if (!C.move) return '';
    const it = find(C.move.id), list = moveChoices(it.id), active = Math.min(C.move.active, list.length - 1);
    return `<div class="pop list moveto" role="dialog" aria-label="Move ${esc(it.name)} to" style="visibility:hidden">
      <div class="pfind"><input id="mt-q" role="combobox" aria-expanded="true" aria-controls="mt-l" aria-activedescendant="${active >= 0 ? 'mt-o' + active : ''}" aria-label="Move ${esc(it.name)} to" placeholder="Type to find a group or category" value="${esc(C.move.q)}" autocomplete="off"></div>
      <div class="pscroll"><div class="pnote" role="presentation">A group: it becomes a category there. A category: it becomes a line item under it.</div>
        <div id="mt-l" role="listbox" aria-label="Destinations">${list.map((x, i) => `<div class="opt${x.kind === 'group' ? ' grp' : ' in1'}" role="option" id="mt-o${i}" data-mt="${i}" aria-selected="${i === active}"${x.here ? ' aria-disabled="true"' : ''}><span>${esc(x.label)}</span>${x.here ? '<span class="pwhat">here now</span>' : x.c && x.c.hidden ? '<span class="pwhat">hidden</span>' : ''}</div>`).join('')
          || '<div class="pnote" role="presentation">Nothing matches.</div>'}</div></div></div>`;
  }
  function placeMoveTo(m) {
    const box = $('.moveto:not(.mergeto)', m); if (!box) return;
    const b = $(`[data-w="moveto"][data-id="${C.move.id}"]`, m); if (!b) { C.move = null; box.remove(); return; }
    const r = b.getBoundingClientRect(), h = box.offsetHeight, w = box.offsetWidth;
    box.style.left = Math.max(8, Math.min(r.right - w, innerWidth - w - 8)) + 'px';
    box.style.top = (r.bottom + 4 + h > innerHeight - 8 ? Math.max(8, r.top - 4 - h) : r.bottom + 4) + 'px';
    box.style.visibility = '';
    const sel = $('.moveto:not(.mergeto) [aria-selected="true"]', m); if (sel) sel.scrollIntoView({ block: 'nearest' });
  }
  /* The invented server's answers to a move, in the order the real one checks (CategoryService.MoveAsync and
     CategoryRules.RequireCanHoldItemsAsync). */
  const hasMoney = c => !!(c.allocated || c.spent || c.available);
  function moveRefusal(it, x) {
    if (x.kind !== 'cat') return '';
    const d = x.c;
    if (it.kind === 'system') return `${it.name} is a payment category, so it cannot be a line item.`;
    if (it.children && it.children.length) return `${it.name} holds line items of its own, so it cannot become a line item.`;
    if (d.children && d.children.length) return '';
    if (d.kind === 'system') return `${d.name} is a payment category, so it cannot hold line items.`;
    if (hasMoney(d)) return `${d.name} already has transactions or allocations, so it cannot hold line items.`;
    if (d.need) return `${d.name} has a Needed amount. Remove it before adding line items.`;
    return '';
  }
  /* The refusals that carry category_has_history: the window asks for a name instead of showing them. */
  const hasHistory = d => d.kind !== 'system' && !(d.children && d.children.length) && (hasMoney(d) || !!d.need);
  function doMove(i) {
    const it = find(C.move.id), x = moveChoices(it.id)[i]; if (!x || x.here) return '#mt-q';
    const id = it.id; C.move = null;
    const why = moveRefusal(it, x);
    if (why && x.kind === 'cat' && hasHistory(x.c) && it.kind !== 'system' && !(it.children && it.children.length)) {
      C.err = null; C.ask = { at: id, parent: x.c, draft: '', item: it }; return '#cw-hold';
    }
    if (why) { C.err = { at: id, text: why }; return `[data-w="moveto"][data-id="${id}"]`; }
    C.err = null;
    const from = place(id), oldParent = parentOf(id);
    from.list.splice(from.i, 1);
    if (oldParent && !oldParent.children.length) delete oldParent.children;
    if (x.kind === 'group') x.g.items.push(it); else (x.c.children = x.c.children || []).push(it);
    C.found = id;
    toast(x.kind === 'group' ? `${it.name} is now a category in ${x.g.name}` : `${it.name} is now a line item under ${x.label}`);
    pageRefresh();
    return `[data-w="moveto"][data-id="${id}"]`;
  }

  /* One name, one category or line item, wherever it sits, case ignored (groups are not counted). */
  function nameRefusal(name, selfId) {
    for (const g of GROUPS) for (const c of g.items) for (const k of [c, ...(c.children || [])]) {
      if (k.id === selfId || k.name.toLowerCase() !== name.toLowerCase()) continue;
      const where = k === c ? g.name : `${g.name}: ${c.name}`;
      return `There is already a category called ${k.name} (in ${where}). Names are used once.${k.hidden ? ' It is hidden.' : ''}`;
    }
    return '';
  }
  const blank = (id, name) => ({ id, name, kind: 'monthly', perMonth: 0, need: 0, allocated: 0, spent: 0, available: 0, cover: 0 });
  function saveRename() {
    const id = C.rename; if (!id) return;
    const v = C.draft.trim().replace(/\s+/g, ' '), g = GROUPS.find(x => x.id === id), it = g || find(id);
    if (!v || v === it.name) { C.rename = null; C.err = null; return; }
    const why = g ? '' : nameRefusal(v, id);
    if (why) { C.err = { at: id, text: why }; return; }
    it.name = v; C.rename = null; C.err = null; toast(`Renamed to ${v}`); pageRefresh();
  }
  function submitAdd(form) {
    const key = form.querySelector('input').dataset.cwAdd, v = (C.adds[key] || '').trim().replace(/\s+/g, ' '), id = form.dataset.id;
    if (!v) return;
    const kind = form.dataset.cwForm;
    const why = kind === 'grp-add' ? '' : nameRefusal(v);
    if (why) { C.err = { at: key, text: why }; return; }
    if (kind === 'cat-additem' && hasHistory(find(id))) { C.err = null; C.ask = { at: key, parent: find(id), draft: '', item: null }; return; }
    C.err = null; C.adds[key] = '';
    const nid = 'c' + Date.now();
    if (kind === 'grp-add') GROUPS.push({ id: nid, name: v, items: [] });
    else if (kind === 'cat-add') GROUPS.find(g => g.id === id).items.push(blank(nid, v));
    else { const c = find(id); (c.children = c.children || []).push(blank(nid, v)); C.addingTo = null; }
    toast(`${v} added`); pageRefresh();
  }
  /* The same request again with holdExistingAs: the category with the history becomes the first line item, renamed, under
     a new category that takes its name and place; its money, transactions and need stay with it. */
  function submitAsk() {
    const a = C.ask, v = a.draft.trim(), d = a.parent;
    if (d.hidden) { C.err = { at: 'ask', text: `${d.name} is hidden. Show it before naming a line item to hold what is there.` }; return '#cw-hold'; }
    if (!v) { C.err = { at: 'ask', text: 'A name is required.' }; return '#cw-hold'; }
    const arriving = a.item ? a.item.name : (C.adds[a.at] || '').trim().replace(/\s+/g, ' ');
    const why = nameRefusal(v) || (v.toLowerCase() === arriving.toLowerCase() ? `${arriving} is the new line item's name too. Names are used once.` : '');
    if (why) { C.err = { at: 'ask', text: why }; return '#cw-hold'; }
    const g = groupOf(d.id), held = { ...d, name: v }, parent = { id: 'c' + Date.now(), name: d.name, children: [held] };
    g.items.splice(g.items.indexOf(d), 1, parent);
    if (a.item) {
      const from = place(a.item.id), oldParent = parentOf(a.item.id);
      from.list.splice(from.i, 1);
      if (oldParent && !oldParent.children.length) delete oldParent.children;
      parent.children.push(a.item); C.found = a.item.id;
      toast(`${a.item.name} is now a line item under ${g.name}: ${parent.name}`);
    } else {
      parent.children.push(blank('c' + Date.now() + 'n', arriving)); C.adds[a.at] = ''; C.addingTo = null;
      toast(`${arriving} added to ${parent.name}`);
    }
    C.ask = null; C.err = null; pageRefresh();
    return a.item ? `[data-w="moveto"][data-id="${a.item.id}"]` : `[data-w="cat-additem"][data-id="${parent.id}"]`;
  }
  /* Escape or Cancel: the add box comes back with what was typed, or the focus goes back to the row's Move to. */
  function cancelAsk() {
    const a = C.ask; C.ask = null; C.err = null;
    return a.item ? `[data-w="moveto"][data-id="${a.item.id}"]` : `[data-cw-add="${a.at}"]`;
  }
  function catAct(what, id) {
    C.err = null; C.found = null;
    if (what === 'grp-up' || what === 'grp-down' || what === 'cat-up' || what === 'cat-down') {
      const p = what.startsWith('grp') ? { list: GROUPS, i: GROUPS.findIndex(g => g.id === id) } : place(id), j = p.i + (what.endsWith('up') ? -1 : 1);
      /* An end is aria-disabled, never disabled, so the focus stays on the button; the app also holds every up and down while an order is on its way (SPEC 4.32). */
      if (j < 0 || j >= p.list.length) return;
      [p.list[p.i], p.list[j]] = [p.list[j], p.list[p.i]]; toast(`${p.list[j].name} moved`); pageRefresh();
    } else if (what === 'cat-hide' || what === 'cat-return') {
      const it = find(id);
      if (!it.hidden && it.kind === 'system') { C.err = { at: id, text: `${it.name} is the payment category of ${it.id === 'cardpay' ? 'Credit card' : 'Home loan'}. Close the account to hide it.` }; return; }
      /* Owner, 4 December 2026 (hidden.html): hiding asks first while the category holds money this month or has anything
         allocated in later months (it.later stands in for the server's funding.laterAllocatedCents), and an overspent one
         is covered first; a category holding line items is judged by them. Return to Unallocated, then hide is one write
         (POST /budget/{month}/hide): this month's Available goes back to Unallocated and every later month's allocation is
         set to zero (one undo step), and the category is hidden. The app judges the question from the newest read of the
         month on every render; this static page keeps the figures it asked about. */
      if (!it.hidden && what === 'cat-hide') {
        const over = (it.children || [it]).find(l => l.available < 0);
        const hid = (it.children || []).find(k => k.hidden && k.available);
        if (hid) { C.err = { at: id, text: hid.available > 0 ? `${hid.name}, a hidden line item of ${it.name}, still holds ${fmt(hid.available)}. Show it and return its money first.` : `${hid.name}, a hidden line item of ${it.name}, is overspent by ${fmt(-hid.available)}. Show it and cover it first.` }; return; }
        if (it.children && it.children.some(k => k.available || k.later)) { C.err = { at: id, text: `${it.name} has line items holding money. Hide each line item first.` }; return; }
        if (over) { C.err = { at: id, text: `${it.name} is overspent by ${fmt(-over.available)}. Cover it first.` }; return; }
        if (!it.children && (it.available || it.later)) { C.hide = { id, cents: it.available, later: it.later || 0 }; return; }
      }
      let words = '';
      if (what === 'cat-return') {
        const cents = C.hide.cents, later = C.hide.later; C.hide = null;
        it.allocated -= cents; it.available -= cents; it.later = 0; if (typeof state !== 'undefined') state.unallocated += cents;
        words = `Returned ${fmt(cents)}${later ? ` and ${fmt(later)} from later months` : ''} to Unallocated. `;
      }
      it.hidden = !it.hidden; toast(`${words}${it.name} ${it.hidden ? 'hidden' : 'shown'}`); pageRefresh();
    } else if (what === 'cat-delete') {
      const it = find(id), p = place(id); C.confirm = null;
      if (it.kind === 'system') { C.err = { at: id, text: `${it.name} is the payment category of an account, so it cannot be deleted while the account exists.` }; return; }
      if (it.children?.length) { C.err = { at: id, text: `${it.name} holds line items. Delete or move them first.` }; return; }
      if (it.spent) { C.err = { at: id, text: `${it.name} has transactions. Move them to another category first.` }; return; }
      if (it.allocated || it.available) { C.err = { at: id, text: `${it.name} has money allocated in the budget, so it cannot be deleted.` }; return; }
      const parent = parentOf(id);
      p.list.splice(p.i, 1); if (parent && !parent.children.length) delete parent.children;
      toast(`${it.name} deleted`); pageRefresh();
    }
  }

  /* ================= Income ================= */
  /* edit: the index of the pay open for editing, or 'new' for the add form (which keeps its Add pay button: a new pay
     needs all of its fields before it exists). err: { field, text }. */
  const HOW_OFTEN = [['Every week on Friday', 52], ['Every fortnight on Thursday', 26], ['Monthly on the 15th', 12], ['Wednesday after the last Friday of the month', 12]];
  const P = { edit: null, confirm: null, err: null, draft: {} };
  const payErr = f => P.err && P.err.field === f ? `<small role="alert" id="pf-err">${esc(P.err.text)}</small>` : '';
  const payInvalid = f => P.err && P.err.field === f ? ' aria-invalid="true" aria-describedby="pf-err"' : '';
  function payFields(p, isNew) {
    const v = (k, fallback) => P.draft[k] ?? fallback;
    return `<div class="two"><div class="field sm"><label for="pf-name">Name</label><input id="pf-name" data-pf="who" value="${esc(v('who', p.who))}" placeholder="For example, Alex" autocomplete="off"${payInvalid('who')}>${payErr('who')}</div>
        <div class="field sm"><label for="pf-amount">Amount</label><input id="pf-amount" data-pf="amount" inputmode="decimal" placeholder="0.00" value="${esc(v('amount', p.amount ? (p.amount / 100).toFixed(2) : ''))}" autocomplete="off"${payInvalid('amount')}>${payErr('amount')}</div></div>
      <div class="field sm"><label for="pf-often">How often</label><select id="pf-often" data-pf="rule">${HOW_OFTEN.map(([r]) => `<option ${r === v('rule', p.rule) ? 'selected' : ''}>${r}</option>`).join('')}</select></div>
      <p class="note">The app has the full schedule here: start date, pattern and weekend rule, as in the need window.</p>
      <p class="note">An estimate of when money comes in. It never changes Unallocated.</p>`;
  }
  function payBody() {
    const list = PAYS.map((p, i) => {
      const open = P.edit === i;
      return `<li class="${open ? 'editing' : ''}"><span class="mmain"><b>${esc(p.who)}</b><small>${esc(p.rule)}. Next ${day(iso(p.next))}</small></span>
      <span class="mamt">${fmt(p.amount)}</span><span class="acts">${P.confirm === i
        ? `<span role="alert">Delete ${esc(p.who)}?</span><button type="button" class="btn sm" data-w="pay-delete" data-i="${i}">Yes, delete</button><button type="button" class="btn ghost sm" data-w="pay-keep" data-i="${i}">Cancel</button>`
        : `<button type="button" class="btn ghost sm" data-w="pay-edit" data-i="${i}" aria-expanded="${open}" aria-label="${open ? 'Close' : 'Edit'} ${esc(p.who)}">${open ? 'Close' : 'Edit'}</button><button type="button" class="btn ghost sm" data-w="pay-ask" data-i="${i}" aria-label="Delete ${esc(p.who)}">Delete</button>`}</span></li>
      ${open ? `<li class="payedit" role="group" aria-label="Edit ${esc(p.who)}">${payFields(p)}</li>` : ''}`;
    }).join('');
    const add = P.edit === 'new'
      ? `<form class="subform" data-pw-form="add" aria-label="Add a pay">${payFields({ who: '', amount: 0, rule: HOW_OFTEN[0][0] }, true)}
          <div class="btnrow" style="margin-top:0"><button class="btn blue" type="submit">Add</button><button class="btn ghost" type="button" data-w="pay-cancel">Cancel</button></div></form>`
      : `<div class="btnrow" style="margin-top:0"><button type="button" class="btn blue" data-w="pay-new">Add a pay</button></div>`;
    return `<p class="note">Pays feed weeks until pay, Coming up, the Runway and Plan.</p>
      ${PAYS.length ? `<ul class="mlist">${list}</ul>` : '<p class="note">No pay set up yet.</p>'}${add}`;
  }
  /* One field of a pay being edited, saved on its own. */
  function savePayField(k) {
    const p = PAYS[P.edit]; if (!p || P.draft[k] === undefined) return;
    const raw = P.draft[k]; P.err = null;
    if (k === 'who') {
      const v = raw.trim(); if (!v) { P.err = { field: 'who', text: 'Enter a name, such as an employer.' }; return; }
      if (v !== p.who) { p.who = v; toast(`Saved: ${v}`); }
    } else if (k === 'amount') {
      const c = applyEntry(raw, p.amount); if (c === null || c < 0) { P.err = { field: 'amount', text: 'Enter the amount of each pay.' }; return; }
      if (c !== p.amount) { p.amount = c; toast(`${p.who}: ${fmt(c)} each time`); }
    } else if (k === 'rule' && raw !== p.rule) { p.rule = raw; p.perYear = HOW_OFTEN.find(([r]) => r === raw)[1]; toast(`${p.who}: ${raw.charAt(0).toLowerCase() + raw.slice(1)}`); }
    delete P.draft[k]; pageRefresh();
  }

  /* ================= Payees ================= */
  const PAYEES = [
    { id: 'p1', name: 'Harvest Lane Grocer', choice: 'mostUsed', count: 14, other: [{ id: 'n1', name: 'HARVEST LANE GROCER 0417' }, { id: 'n2', name: 'Harvest Lane Gr Bayside' }],
      rules: [{ id: 'r1', kind: 'equals', text: 'HARVEST LANE GROCER 0417 BAYSIDE' }, { id: 'r2', kind: 'contains', text: 'HARVEST LANE' }] },
    { id: 'p2', name: 'Saltbush Kitchen', choice: 'mostUsed', count: 3, other: [] },
    { id: 'p3', name: 'Coastline Fuel', choice: 'lastUsed', count: 9, other: [{ id: 'n3', name: 'COASTLINE FUEL 22' }] },
    { id: 'p4', name: 'Corner Fruit Shop', choice: 'mostUsed', count: 4, other: [] },
    { id: 'p5', name: 'EFTPOS 4471 Bayside News', choice: 'mostUsed', count: 1, other: [] },
    { id: 'p6', name: 'Evergas', choice: 'mostUsed', count: 6, other: [] },
    { id: 'p7', name: 'Southern Mobile', choice: 'mostUsed', count: 12, other: [{ id: 'n4', name: 'STHN MOBILE PTY' }] },
    { id: 'p8', name: 'Driftwood Picture Framers', choice: 'mostUsed', count: 0, other: [] },
    { id: 'p9', name: 'Card autopay', choice: 'mostUsed', count: 0, other: [], pays: 'card' },
  ];
  /* Payee rules (docs/SPEC.md 4.12, "Payee rules"): a bank feed row whose name matches one arrives with the rule's payee.
     choice (4.12, "The payee's category"): which category from its history a row for the payee takes, most used or last used. */
  const CHOICE_WORDS = { mostUsed: 'Most used', lastUsed: 'Last used' };
  for (const p of PAYEES) p.rules = p.rules || [];
  const Y = { sel: null, filter: '', draft: null, into: '', confirm: null, problem: '', unusedAsk: false, ruleKind: 'equals', ruleText: '' };
  const KIND_WORDS = { equals: 'Equals', contains: 'Contains' };
  /* Payments from the bank (docs/SPEC.md 4.24): pays, the card or loan this payee pays; money out that arrives for it is that payment. */
  const payName = id => ACCOUNTS.find(a => a.id === id)?.name ?? '';
  const usedBy = p => p.count ? `Used by ${txWords(p.count)}` : p.pays ? `Used for payments to ${payName(p.pays)}` : p.rules.length ? 'Used by its rules' : '';
  const norm = s => s.trim().replace(/\s+/g, ' ').toUpperCase();
  const txWords = n => n === 1 ? '1 transaction' : `${n} transactions`;
  const byName = (a, b) => a.name.localeCompare(b.name, 'en-AU', { sensitivity: 'base' });
  const payeeById = id => PAYEES.find(p => p.id === id);
  const matches = (p, f) => { const q = f.trim().toLowerCase(); return !q || p.name.toLowerCase().includes(q) || p.other.some(n => n.name.toLowerCase().includes(q)); };
  function pyListHtml() {
    if (!PAYEES.length) return '<p class="emptynote">No payees yet. They are added as transactions are entered or imported.</p>';
    const shown = [...PAYEES].sort(byName).filter(p => matches(p, Y.filter));
    return `<ul class="pylist" aria-label="Payees">${shown.map(p => `<li><button type="button" id="py-${p.id}" data-w="py-pick" data-id="${p.id}" ${Y.sel === p.id ? 'aria-current="true"' : ''}>
        <b>${esc(p.name)}</b><small>${p.count ? txWords(p.count) : esc(usedBy(p)) || 'Not used'}</small>${p.other.length ? `<small>Also ${p.other.map(n => esc(n.name)).join(', ')}</small>` : ''}</button></li>`).join('')}</ul>
      ${shown.length ? '' : '<p class="emptynote">Nothing matches.</p>'}`;
  }
  function pyDetailHtml() {
    const p = payeeById(Y.sel);
    if (!p) return '<p class="note">Choose a payee.</p>';
    const into = payeeById(Y.into), others = PAYEES.filter(x => x.id !== p.id).sort(byName), c = Y.confirm;
    const nameRow = `<div class="prow"><span class="lbl"><label for="py-name">Name</label></span><div>
        <input id="py-name" class="field-in" data-py-name="1" value="${esc(Y.draft ?? p.name)}" autocomplete="off">
        <small>The old name is kept as an other name.</small></div></div>`;
    const catRow = `<div class="prow"><span class="lbl"><label for="py-cat">Category</label></span><div class="field sm">
        <select id="py-cat" data-py-cat="1">${Object.entries(CHOICE_WORDS).map(([k, w]) => `<option value="${k}" ${k === p.choice ? 'selected' : ''}>${w}</option>`).join('')}</select>
        <small>New rows take the category this picks.</small></div></div>`;
    const payRow = `<div class="prow"><span class="lbl"><label for="py-pays">From the bank</label></span><div class="field sm">
        <select id="py-pays" data-py-pays="1"><option value="">An ordinary transaction</option>${ACCOUNTS.filter(a => (a.group === 'credit' || a.group === 'loan') && (!a.closed || a.id === p.pays)).map(a => `<option value="${a.id}" ${a.id === p.pays ? 'selected' : ''}>Payment: ${esc(a.name)}</option>`).join('')}</select>
        ${p.pays ? '<small>Bank rows paying this payee come in as this payment.</small>' : ''}</div></div>`;
    const mergeBody = c === 'merge' && into
      ? `<div class="warnbox" role="group" aria-label="Confirm merge"><p><b>Merge ${esc(p.name)} into ${esc(into.name)}?</b></p>
          <p>${txWords(p.count)} and ${esc(p.name)}’s names move to ${esc(into.name)}, and ${esc(p.name)} is deleted. This cannot be undone.</p>
          <div class="btnrow"><button type="button" class="btn blue sm" data-w="py-merge-yes">Yes, merge</button><button type="button" class="btn ghost sm" data-w="py-cancel">Cancel</button></div></div>`
      : `<div class="inline field sm"><select id="py-into" data-py-into="1"><option value="">Choose a payee</option>${others.map(x => `<option value="${x.id}" ${x.id === Y.into ? 'selected' : ''}>${esc(x.name)}</option>`).join('')}</select>
          <button type="button" class="btn ghost sm" data-w="py-merge" ${Y.into ? '' : 'disabled'}>Merge</button></div>
        <small>For one shop that came in under two names.</small>`;
    const ask = c && c.name ? p.other.find(n => n.id === c.name) : null;
    const nameList = !p.other.length ? '<p class="note">No other names.</p>'
      : `<ul class="mlist">${p.other.map(n => `<li><span class="mmain">${esc(n.name)}</span><span class="acts"><button type="button" class="btn ghost sm" data-w="py-name-ask" data-id="${n.id}" aria-label="Remove ${esc(n.name)}">Remove</button></span></li>`).join('')}</ul>`;
    const removeBox = !ask ? '' : `<div class="warnbox" role="group" aria-label="Confirm removing a name"><p><b>Remove ${esc(ask.name)}?</b></p>
        <p>New rows named ${esc(ask.name)} will make a new payee. Re-running an import moves its unchanged rows named ${esc(ask.name)} to whatever ${esc(ask.name)} means then.</p>
        <div class="btnrow"><button type="button" class="btn blue sm" data-w="py-name-yes" data-id="${ask.id}">Yes, remove</button><button type="button" class="btn ghost sm" data-w="py-cancel">Cancel</button></div></div>`;
    const sorted = [...p.rules].sort((a, b) => (a.kind === b.kind ? 0 : a.kind === 'equals' ? -1 : 1) || a.text.localeCompare(b.text, 'en-AU', { sensitivity: 'base' }));
    const ruleList = !sorted.length ? '<p class="note">No rules.</p>'
      : `<ul class="mlist" aria-label="Rules of ${esc(p.name)}">${sorted.map(r => `<li><span class="mmain">${KIND_WORDS[r.kind]} ${esc(r.text)}</span><span class="acts"><button type="button" class="btn ghost sm" data-w="py-rule-remove" data-id="${r.id}" aria-label="Remove ${KIND_WORDS[r.kind]} ${esc(r.text)}">Remove</button></span></li>`).join('')}</ul>`;
    const ruleAdd = `<form class="inline field sm pyrule" data-py-rule="1"><label class="sr-only" for="py-rule-kind">Kind of rule</label><select id="py-rule-kind" data-py-rule-kind="1">${Object.entries(KIND_WORDS).map(([k, w]) => `<option value="${k}" ${Y.ruleKind === k ? 'selected' : ''}>${w}</option>`).join('')}</select>
        <label class="sr-only" for="py-rule-text">Rule text</label><input id="py-rule-text" data-py-rule-text="1" value="${esc(Y.ruleText)}" placeholder="Name from the bank" autocomplete="off">
        <button type="submit" class="btn ghost sm" aria-label="Add rule">Add</button></form>`;
    const rulesRow = `<div class="prow"><span class="lbl">Rules${infoTip('rules', 'About rules', ['Bank feed rows that match a rule get this payee.',
        'Equals matches the whole name; Contains matches it anywhere in the name.', 'Changing the payee on a waiting bank row adds an Equals rule.'])}</span><div>${ruleList}${ruleAdd}</div></div>`;
    const delRow = `<div class="prow"><span class="lbl">Delete</span><div>${usedBy(p)
        ? '<p class="note">In use, so it cannot be deleted. Merge it instead.</p>'
        : c === 'delete'
          ? `<div class="warnbox" role="group" aria-label="Confirm delete"><p><b>Delete ${esc(p.name)}?</b> It and its names are removed. This cannot be undone.</p>
              <div class="btnrow"><button type="button" class="btn blue sm" data-w="py-delete-yes">Yes, delete</button><button type="button" class="btn ghost sm" data-w="py-cancel">Cancel</button></div></div>`
          : '<div class="btnrow"><button type="button" class="btn ghost sm" data-w="py-delete">Delete</button></div>'}</div></div>`;
    return `<div class="ptitle"><div><h3 id="py-title" tabindex="-1">${esc(p.name)}</h3><small>${esc(usedBy(p)) || 'Not used'}</small></div></div>
      ${Y.problem ? `<p class="err" role="alert">${esc(Y.problem)}</p>` : ''}${nameRow}${catRow}${payRow}
      <div class="prow"><span class="lbl"><label for="py-into">Merge into</label></span><div>${mergeBody}</div></div>
      <div class="prow"><span class="lbl">Other names</span><div>${nameList}${removeBox}<small>Names this payee also answers to, such as a bank statement’s.</small></div></div>${rulesRow}${delRow}`;
  }
  /* Delete unused: every payee no transaction or rule uses, after one question. */
  function pyFootHtml() {
    const n = PAYEES.filter(p => !usedBy(p)).length, words = n === 1 ? '1 payee' : `${n} payees`;
    return `<div class="pyfoot">${Y.unusedAsk
      ? `<div class="warnbox" role="group" aria-label="Confirm deleting unused payees"><p><b>Delete ${n} unused ${n === 1 ? 'payee and its' : 'payees and their'} other names?</b> This cannot be undone.</p>
          <div class="btnrow"><button type="button" class="btn blue sm" data-w="py-unused-yes">Yes, delete</button><button type="button" class="btn ghost sm" data-w="py-unused-no">Cancel</button></div></div>`
      : `<div class="btnrow"><button type="button" class="btn ghost sm" data-w="py-unused" ${n ? '' : 'disabled title="Every payee is used by a transaction, a rule or a payment."'}>Delete unused (${n})</button></div>`}</div>`;
  }
  function pyBody() {
    return `<div class="pyside"><div class="field sm pyfilter"><label for="py-filter">Search payees</label><input id="py-filter" type="search" placeholder="Name or other name" value="${esc(Y.filter)}" data-py-filter="1" autocomplete="off"></div>
        <div style="overflow:auto;min-height:0" id="py-listwrap">${pyListHtml()}</div>${pyFootHtml()}</div>
      <section class="pydetail" id="py-panel" aria-label="Chosen payee">${pyDetailHtml()}</section>`;
  }
  /* The invented server's answers. */
  function pyAct(what, arg) {
    const p = payeeById(Y.sel); if (!p) return;
    Y.problem = '';
    if (what === 'rename') {
      if (Y.draft === null) return;
      const shown = Y.draft.trim().replace(/\s+/g, ' ');
      if (!shown) { Y.problem = 'name cannot be empty.'; return; }
      if (shown === p.name) { Y.draft = null; return; }
      const key = norm(shown), mine = norm(p.name) === key || p.other.some(n => norm(n.name) === key);
      if (!mine && PAYEES.some(x => x.id !== p.id && (norm(x.name) === key || x.other.some(n => norm(n.name) === key)))) { Y.problem = `Another payee already answers to ${shown}. Merge this payee into it instead.`; return; }
      const old = p.name;
      p.other = p.other.filter(n => norm(n.name) !== key);
      if (norm(old) !== key) p.other.push({ id: 'n' + Date.now(), name: old });
      p.other.sort(byName); p.name = shown; Y.draft = null; toast(`Renamed to ${shown}`);
    } else if (what === 'merge') {
      const into = payeeById(Y.into); if (!into) return;
      into.count += p.count; into.other.push({ id: 'n' + Date.now(), name: p.name }, ...p.other); into.other.sort(byName);
      into.rules.push(...p.rules);
      PAYEES.splice(PAYEES.indexOf(p), 1);
      Object.assign(Y, { sel: into.id, into: '', confirm: null, draft: null }); toast(`${p.name} merged into ${into.name}`);
    } else if (what === 'name') {
      p.other = p.other.filter(n => n.id !== arg); Y.confirm = null; toast('Name removed');
    } else if (what === 'delete') {
      PAYEES.splice(PAYEES.indexOf(p), 1); Object.assign(Y, { sel: null, confirm: null }); toast(`${p.name} deleted`);
    } else if (what === 'rule-add') {
      const text = Y.ruleText.trim().replace(/\s+/g, ' ');
      if (!text) { Y.problem = 'text cannot be empty.'; return; }
      if (PAYEES.some(x => x.rules.some(r => r.kind === Y.ruleKind && norm(r.text) === norm(text)))) { Y.problem = 'Another rule already uses this text.'; return; }
      p.rules.push({ id: 'r' + Date.now(), kind: Y.ruleKind, text }); Y.ruleText = '';
      /* The real server says how many waiting rows the rules moved (to whichever payee each rule gave): never this payee's count. */
      toast(`Rule added: ${KIND_WORDS[Y.ruleKind]} ${text}`);
    } else if (what === 'rule-remove') {
      const r = p.rules.find(x => x.id === arg); p.rules = p.rules.filter(x => x.id !== arg); if (r) toast(`Rule removed: ${KIND_WORDS[r.kind]} ${r.text}`);
    }
  }

  /* ================= Accounts (SPEC 4.32, owner 17 December 2026) ================= */
  /* Open accounts under the side panel's group headings, in its order, each with ↑ and ↓ and Edit…; closed accounts last under
     Closed, with Edit… only (reopening is in the dialog). ↑ and ↓ save at once with PUT /accounts/order (the group's open
     accounts, this one moved one place); Add account sits at the top; an end is aria-disabled, never disabled, so the focus stays; the app also holds every ↑
     and ↓ while an order is on its way. Edit… and Add account open the same dialog the side panel does, over the window. */
  const A = { err: null };
  function acBody() {
    const row = (a, list, i) => {
      const arrows = a.closed ? '' : `<button type="button" class="btn ghost sm" aria-label="Move ${esc(a.name)} up" data-w="ac-up" data-id="${a.id}" ${i === 0 ? 'aria-disabled="true"' : ''}>↑</button>
          <button type="button" class="btn ghost sm" aria-label="Move ${esc(a.name)} down" data-w="ac-down" data-id="${a.id}" ${i === list.length - 1 ? 'aria-disabled="true"' : ''}>↓</button>`;
      return `<li class="mrow" id="aw-row-${a.id}"><span class="mname">${esc(a.name)}</span>
        <span class="acts">${arrows}<button type="button" class="btn ghost sm" aria-label="Edit ${esc(a.name)}" aria-haspopup="dialog" data-w="ac-edit" data-id="${a.id}">Edit…</button></span>
        ${A.err && A.err.at === a.id ? `<p class="err" role="alert">${esc(A.err.text)}</p>` : ''}</li>`;
    };
    const groups = ACCT_GROUPS.map(([g, label]) => {
      const list = ACCOUNTS.filter(a => g === 'closed' ? a.closed : !a.closed && a.group === g);
      if (!list.length) return '';
      return `<div class="mgroup" role="group" aria-label="${label}"><div class="mrow head"><span class="mname">${label}</span></div>
        <ul>${list.map((a, i) => row(a, list, i)).join('')}</ul></div>`;
    }).join('');
    /* Add account at the top (owner, 17 December 2026): never below the list, so it is not past many closed accounts. */
    return `<p><button type="button" class="btn ghost" data-w="ac-add" aria-haspopup="dialog">Add account</button></p>
      <p class="note">The order here is the side panel's.</p>${groups}`;
  }
  function acMove(what, id) {
    A.err = null;
    const a = ACCOUNTS.find(x => x.id === id), list = ACCOUNTS.filter(x => !x.closed && x.group === a.group);
    const i = list.indexOf(a), j = i + (what === 'ac-up' ? -1 : 1);
    if (j < 0 || j >= list.length) return;
    const ai = ACCOUNTS.indexOf(a), aj = ACCOUNTS.indexOf(list[j]);
    [ACCOUNTS[ai], ACCOUNTS[aj]] = [ACCOUNTS[aj], ACCOUNTS[ai]];
    toast(`${a.name} moved`); pageRefresh();
  }
  /* After the account dialog opened from here closes: the list as it now stands, the focus on what opened the dialog. */
  window.winRedraw = back => { if (!W.open) return; draw(); pageRefresh(); if (back && back.isConnected) back.focus(); else { const d = back && back.dataset, el = d && d.w ? $(`#win [data-w="${d.w}"]${d.id ? `[data-id="${d.id}"]` : ''}`) : null; (el || $('#win-title'))?.focus(); } };

  /* ================= The window ================= */
  function winHtml() {
    const t = TITLES[W.open], body = { accounts: acBody, categories: catBody, income: payBody, payees: pyBody }[W.open]();
    return `<div class="winveil"><div class="win${W.wide ? ' wide' : ''}" role="dialog" aria-modal="true" aria-labelledby="win-title" aria-describedby="win-sub">
      <header class="winhead"><div><h2 id="win-title" tabindex="-1">${t}</h2><p id="win-sub">${esc(currentBudget().name)}</p></div>
        <button type="button" class="winx" data-w="close" aria-label="Close ${t}" title="Close (Esc)">${XICON}</button></header>
      <div class="winbody${W.open === 'payees' ? ' split' : ''}">${body}</div>
      <footer class="winfoot"><p class="note">Every change is saved as you make it.</p><button type="button" class="btn blue" data-w="close">Done</button></footer>
      ${W.open === 'categories' ? moveToHtml() + mergeToHtml() : ''}</div></div>`;
  }
  /* What has the focus, as a selector that finds the same control after a redraw. */
  function focusKey(el) {
    if (!el || !el.closest || !el.closest('#win')) return null;
    if (el.id) return '#' + CSS.escape(el.id);
    if (el.dataset.w) return `[data-w="${el.dataset.w}"]${el.dataset.id ? `[data-id="${el.dataset.id}"]` : ''}${el.dataset.i ? `[data-i="${el.dataset.i}"]` : ''}`;
    if (el.dataset.cwAdd) return `[data-cw-add="${el.dataset.cwAdd}"]`;
    return null;
  }
  function draw(focus) {
    let m = $('#win');
    if (!m) { m = document.createElement('div'); m.id = 'win'; document.body.appendChild(m); wire(m); }
    if (!W.open) { draw.busy = true; m.innerHTML = ''; draw.busy = false; return; }
    const keep = focus || focusKey(document.activeElement);
    const scrolls = ['.winbody', '#py-listwrap', '#py-panel'].map(q => { const e = $(q, m); return e ? e.scrollTop : 0; });
    draw.busy = true; m.innerHTML = winHtml(); draw.busy = false;
    ['.winbody', '#py-listwrap', '#py-panel'].forEach((q, i) => { const e = $(q, m); if (e) e.scrollTop = scrolls[i]; });
    placeMoveTo(m);
    if (C.merge) placeMergeTo(m);
    const auto = $('[data-autofocus]', m);
    const el = (keep && $(keep, m)) || auto;
    if (el) {
      el.focus({ preventScroll: !!keep && !focus });
      if (el.matches('input:not([type=search])')) { if (draw.select) el.select(); else el.setSelectionRange(el.value.length, el.value.length); }
    }
    draw.select = false;
  }
  function openWin(name, opts = {}) {
    if (viewOnly()) return;   /* Accounts, Categories, Income and Payees change the budget: not there for a person who only views */
    W.open = name; W.back = opts.back || document.activeElement;
    if (name === 'categories') { Object.assign(C, { rename: null, confirm: null, addingTo: null, err: null, move: null, ask: null, hide: null, merge: null, mergeAsk: null, gconfirm: null, found: opts.at || null }); }
    draw(opts.at ? `#cw-row-${opts.at}` : '#win-title');
    if (opts.at) { const r = $(`#cw-row-${opts.at}`); if (r) r.scrollIntoView({ block: 'center' }); }
  }
  /* The page's own place to return to when the opener has gone: the web client's focusHome (SPEC 4.38), the same places in
     the same order, each passed over when it cannot take the focus (a heading with no tabindex, a disabled button). */
  const FOCUS_HOMES = ['[data-focus-home]', '.acct-head h1', '.mline .mpick', '.budgetname'];
  function focusHome() {
    for (const s of FOCUS_HOMES) { const el = $(s); if (!el) continue; el.focus(); if (document.activeElement === el) return; }
  }
  function closeWin() {
    if (W.open === 'categories' && C.rename) saveRename();
    W.open = null; draw();
    /* Back where it was opened from (a selector when the page behind may have been redrawn meanwhile); failing that, home. */
    const back = typeof W.back === 'string' ? $(W.back) : W.back;
    if (back && back.isConnected) back.focus(); else focusHome();
  }
  window.openWin = openWin;
  window.winIsOpen = () => !!W.open;
  window.categoryNameRefusal = nameRefusal;

  function act(t) {
    const d = t.dataset, id = d.id, i = Number(d.i);
    let focus = null;
    switch (d.w) {
      case 'close': return closeWin();
      /* accounts */
      case 'ac-up': case 'ac-down': acMove(d.w, id); focus = `[data-w="${d.w}"][data-id="${id}"]`; break;
      case 'ac-edit': t.focus(); openAcctForm(id, t); return;
      case 'ac-add': t.focus(); openAcctAdd(t); return;
      /* categories */
      case 'rename': if (C.rename) saveRename(); C.rename = id; C.draft = (GROUPS.find(g => g.id === id) || find(id)).name; C.err = null; C.confirm = null; draw.select = true; focus = '#cw-rename'; break;
      case 'cat-ask': C.confirm = id; C.err = null; focus = `[data-w="cat-keep"][data-id="${id}"]`; break;
      case 'cat-keep': C.confirm = null; focus = `[data-w="cat-ask"][data-id="${id}"]`; break;
      case 'cat-additem': C.addingTo = id; C.err = null; focus = `[data-cw-add="additem:${id}"]`; break;
      case 'additem-cancel': { const was = C.addingTo; C.addingTo = null; C.err = null; focus = `[data-w="cat-additem"][data-id="${was}"]`; break; }
      case 'ask-cancel': focus = cancelAsk(); break;
      case 'moveto': C.move = C.move?.id === id ? null : { id, q: '', active: 0 }; if (C.move) C.move.active = firstFree(); C.err = null; focus = C.move ? '#mt-q' : `[data-w="moveto"][data-id="${id}"]`; break;
      case 'cat-hidekeep': C.hide = null; focus = `[data-w="cat-hide"][data-id="${id}"]`; break;
      case 'mergeinto': C.merge = C.merge?.id === id ? null : { id, q: '', active: 0 }; C.move = null; C.mergeAsk = null; C.err = null; focus = C.merge ? '#mg-q' : `[data-w="mergeinto"][data-id="${id}"]`; break;
      case 'cat-mergekeep': C.mergeAsk = null; focus = `[data-w="mergeinto"][data-id="${id}"]`; break;
      case 'cat-merge': focus = doMerge(id); break;
      case 'grp-ask': C.gconfirm = id; C.err = null; focus = `[data-w="grp-keep"][data-id="${id}"]`; break;
      case 'grp-keep': C.gconfirm = null; focus = `[data-w="grp-ask"][data-id="${id}"]`; break;
      case 'grp-delete': { const g = GROUPS.find(x => x.id === id); C.gconfirm = null; GROUPS.splice(GROUPS.indexOf(g), 1); toast(`${g.name} deleted`); pageRefresh(); focus = '#win-title'; break; }
      case 'grp-up': case 'grp-down': case 'cat-up': case 'cat-down': case 'cat-hide': case 'cat-return': case 'cat-delete':
        catAct(d.w, id); if (d.w === 'cat-delete' && !find(id)) focus = '#win-title';
        else if (d.w === 'cat-hide' && C.hide) focus = `[data-w="cat-return"][data-id="${id}"]`;
        else if (d.w === 'cat-hide' || d.w === 'cat-return') focus = `[data-w="cat-hide"][data-id="${id}"]`;
        break;
      /* income */
      case 'pay-new': P.edit = 'new'; P.draft = {}; P.err = null; P.confirm = null; focus = '#pf-name'; break;
      case 'pay-edit': P.draft = {}; P.err = null; P.edit = P.edit === i ? null : i; P.confirm = null; focus = P.edit === i ? '#pf-name' : `[data-w="pay-edit"][data-i="${i}"]`; break;
      case 'pay-cancel': P.edit = null; P.draft = {}; P.err = null; focus = '[data-w="pay-new"]'; break;
      case 'pay-ask': P.confirm = i; P.edit = null; focus = `[data-w="pay-keep"][data-i="${i}"]`; break;
      case 'pay-keep': P.confirm = null; focus = `[data-w="pay-ask"][data-i="${i}"]`; break;
      case 'pay-delete': { const who = PAYS[i].who; PAYS.splice(i, 1); P.confirm = null; toast(who + ' deleted'); pageRefresh(); focus = '#win-title'; break; }
      /* payees */
      case 'py-pick': if (Y.draft !== null) pyAct('rename'); Object.assign(Y, { sel: id, draft: null, into: '', confirm: null, problem: '', ruleText: '' }); draw(t.matches(':focus-visible') ? '#py-title' : `#py-${id}`); return;
      case 'py-merge': Y.confirm = 'merge'; Y.problem = ''; focus = '[data-w="py-merge-yes"]'; break;
      case 'py-merge-yes': pyAct('merge'); focus = '#py-title'; break;
      case 'py-delete': Y.confirm = 'delete'; Y.problem = ''; focus = '[data-w="py-delete-yes"]'; break;
      case 'py-delete-yes': pyAct('delete'); focus = '#py-filter'; break;
      case 'py-name-ask': Y.confirm = { name: id }; Y.problem = ''; focus = `[data-w="py-name-yes"][data-id="${id}"]`; break;
      case 'py-name-yes': pyAct('name', id); focus = '#py-title'; break;
      case 'py-cancel': Y.confirm = null; focus = '#py-title'; break;
      case 'py-rule-remove': pyAct('rule-remove', id); focus = '#py-rule-text'; break;
      case 'py-unused': Y.unusedAsk = true; focus = '[data-w="py-unused-yes"]'; break;
      case 'py-unused-no': Y.unusedAsk = false; focus = '[data-w="py-unused"]'; break;
      case 'py-unused-yes': {
        const gone = PAYEES.filter(p => !p.count);
        for (const p of gone) PAYEES.splice(PAYEES.indexOf(p), 1);
        if (gone.some(p => p.id === Y.sel)) Object.assign(Y, { sel: null, confirm: null });
        Y.unusedAsk = false; toast(`Deleted ${gone.length === 1 ? '1 payee' : `${gone.length} payees`}`); focus = '#py-filter'; break;
      }
      default: return;
    }
    draw(focus);
  }

  function wire(m) {
    /* Nothing inside reaches the page behind. */
    ['click', 'mousedown', 'focusin', 'contextmenu'].forEach(type => m.addEventListener(type, e => e.stopPropagation()));
    /* A click on the dimmed page does nothing, not even take the focus out of the window. */
    m.addEventListener('mousedown', e => { if (!e.target.closest('.win')) e.preventDefault(); });
    /* Should the focus be outside anyway, Escape still closes the window and no key reaches the page behind. */
    document.addEventListener('keydown', e => {
      if (!W.open || m.contains(e.target) || (e.target.closest && e.target.closest('#modal'))) return;
      e.stopPropagation(); e.preventDefault();
      if (e.key === 'Escape') closeWin(); else $('#win-title', m)?.focus();
    }, true);
    m.addEventListener('click', e => {
      const o = e.target.closest('[data-mt]'); if (o) { const f = doMove(Number(o.dataset.mt)); return draw(f); }
      const mo = e.target.closest('[data-mg]'); if (mo) { const f = doMergeChoice(Number(mo.dataset.mg)); return draw(f); }
      /* A click anywhere else in the window closes Move to or Merge into; a click outside the window does nothing at all. */
      const t = e.target.closest('[data-w]');
      if (C.move && !e.target.closest('.moveto') && !(t && t.dataset.w === 'moveto')) { C.move = null; if (!t) return draw(); }
      if (C.merge && !e.target.closest('.mergeto') && !(t && t.dataset.w === 'mergeinto')) { C.merge = null; if (!t) return draw(); }
      if (t && !t.disabled) act(t);
    });
    m.addEventListener('keydown', e => {
      e.stopPropagation();
      const t = e.target;
      if (t.id === 'mt-q') {
        const n = moveChoices(C.move.id).length;
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); C.move.active = Math.max(0, Math.min(n - 1, C.move.active + (e.key === 'ArrowDown' ? 1 : -1))); return draw('#mt-q'); }
        if (e.key === 'Enter') { e.preventDefault(); if (e.repeat) return; return draw(doMove(C.move.active)); }
        if (e.key === 'Escape') { e.preventDefault(); const id = C.move.id; C.move = null; return draw(`[data-w="moveto"][data-id="${id}"]`); }
        if (e.key === 'Tab') { e.preventDefault(); const id = C.move.id; C.move = null; return draw(`[data-w="moveto"][data-id="${id}"]`); }
      }
      if (t.id === 'mg-q') {
        const n = mergeChoices(C.merge.id).length;
        if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); C.merge.active = Math.max(0, Math.min(n - 1, C.merge.active + (e.key === 'ArrowDown' ? 1 : -1))); return draw('#mg-q'); }
        if (e.key === 'Enter') { e.preventDefault(); if (e.repeat) return; return draw(doMergeChoice(C.merge.active)); }
        if (e.key === 'Escape' || e.key === 'Tab') { e.preventDefault(); const id = C.merge.id; C.merge = null; return draw(`[data-w="mergeinto"][data-id="${id}"]`); }
      }
      /* Escape on the merge's question puts the row back, focus on Merge into…; a held Enter on Merge sends nothing. */
      if (C.mergeAsk && (t.dataset.w === 'cat-merge' || t.dataset.w === 'cat-mergekeep')) {
        if (e.key === 'Escape') { e.preventDefault(); const id = C.mergeAsk.id; C.mergeAsk = null; return draw(`[data-w="mergeinto"][data-id="${id}"]`); }
        if (e.key === 'Enter' && e.repeat) { e.preventDefault(); return; }
      }
      /* Escape on Hide's question puts the row back as it was, focus on Hide; the next Escape closes the window. A held
         Enter on Return and hide sends nothing. */
      if (C.hide && t.closest('.mrow') && (t.dataset.w === 'cat-return' || t.dataset.w === 'cat-hidekeep')) {
        if (e.key === 'Escape') { e.preventDefault(); const id = C.hide.id; C.hide = null; return draw(`[data-w="cat-hide"][data-id="${id}"]`); }
        if (e.key === 'Enter' && e.repeat) { e.preventDefault(); return; }
      }
      if (t.id === 'cw-hold' && e.key === 'Escape') { e.preventDefault(); return draw(cancelAsk()); }
      if (t.id === 'cw-hold' && e.key === 'Enter' && e.repeat) { e.preventDefault(); return; }
      if (t.id === 'cw-rename') {
        if (e.key === 'Enter') { e.preventDefault(); if (e.repeat) return; const id = C.rename; saveRename(); return draw(C.rename ? '#cw-rename' : `[data-w="rename"][data-id="${id}"]`); }
        if (e.key === 'Escape') { e.preventDefault(); const id = C.rename; C.rename = null; C.err = null; return draw(`[data-w="rename"][data-id="${id}"]`); }
      }
      if (t.dataset.cwAdd && e.key === 'Escape' && (t.value || C.addingTo)) {
        e.preventDefault(); C.adds[t.dataset.cwAdd] = ''; C.err = null;
        if (t.dataset.cwAdd.startsWith('additem:')) { const id = C.addingTo; C.addingTo = null; return draw(`[data-w="cat-additem"][data-id="${id}"]`); }
        return draw();
      }
      if (t.id === 'py-name') {
        if (e.key === 'Enter') { e.preventDefault(); if (e.repeat) return; pyAct('rename'); return draw('#py-name'); }
        if (e.key === 'Escape' && Y.draft !== null) { e.preventDefault(); Y.draft = null; Y.problem = ''; return draw('#py-name'); }
      }
      if (t.dataset.pf && P.edit !== 'new' && e.key === 'Enter') { e.preventDefault(); if (e.repeat) return; savePayField(t.dataset.pf); return draw('#' + t.id); }
      if (t.dataset.w === 'py-pick' && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
        e.preventDefault(); const li = t.closest('li'), next = e.key === 'ArrowDown' ? li.nextElementSibling : li.previousElementSibling;
        next?.querySelector('button')?.focus(); return;
      }
      if (e.key === 'Escape') { e.preventDefault(); if (C.move) { const id = C.move.id; C.move = null; return draw(`[data-w="moveto"][data-id="${id}"]`); } return closeWin(); }
      if (e.key === 'Tab') {   /* the focus stays inside the window */
        const stops = [...m.querySelectorAll('.win button:not([disabled]), .win input, .win select, .win [tabindex="0"]')].filter(x => x.offsetParent !== null);
        const at = stops.indexOf(t);
        if (e.shiftKey && at <= 0) { e.preventDefault(); stops[stops.length - 1].focus(); }
        else if (!e.shiftKey && at === stops.length - 1) { e.preventDefault(); stops[0].focus(); }
      }
    });
    m.addEventListener('input', e => {
      const t = e.target;
      if (t.id === 'cw-rename') { C.draft = t.value; if (C.err && C.err.at === C.rename) { C.err = null; draw('#cw-rename'); } }
      else if (t.id === 'cw-hold') { C.ask.draft = t.value; if (C.err && C.err.at === 'ask') { C.err = null; draw('#cw-hold'); } }
      else if (t.dataset.cwAdd) { C.adds[t.dataset.cwAdd] = t.value; if (C.err && C.err.at === t.dataset.cwAdd) { C.err = null; draw(`[data-cw-add="${t.dataset.cwAdd}"]`); } }
      else if (t.id === 'mt-q') { C.move.q = t.value; C.move.active = firstFree(); draw('#mt-q'); }
      else if (t.id === 'mg-q') { C.merge.q = t.value; C.merge.active = 0; draw('#mg-q'); }
      else if (t.dataset.pyFilter) { Y.filter = t.value; $('#py-listwrap').innerHTML = pyListHtml(); }
      else if (t.dataset.pyName) Y.draft = t.value;
      else if (t.dataset.pyRuleText) Y.ruleText = t.value;
      else if (t.dataset.pf) P.draft[t.dataset.pf] = t.value;
    });
    m.addEventListener('change', e => {
      const t = e.target, p = payeeById(Y.sel);
      if (t.dataset.pyCat && p) { p.choice = t.value; toast(`${p.name} now takes its ${CHOICE_WORDS[p.choice].toLowerCase()} category`); draw('#py-cat'); }
      else if (t.dataset.pyPays && p) { p.pays = t.value || undefined; toast(p.pays ? `${p.name} will come in as Payment: ${payName(p.pays)}` : `${p.name} will come in as an ordinary transaction`); draw('#py-pays'); }
      else if (t.dataset.pyInto) { Y.into = t.value; Y.confirm = null; draw('#py-into'); }
      else if (t.dataset.pyRuleKind) Y.ruleKind = t.value;
      else if (t.dataset.pf === 'rule' && P.edit !== 'new') { P.draft.rule = t.value; savePayField('rule'); draw('#pf-often'); }
      else if (t.dataset.pf === 'rule') P.draft.rule = t.value;
    });
    /* Leaving a box saves it, as Enter does. */
    m.addEventListener('focusout', e => {
      if (draw.busy) return;   /* a redraw removing the box is not the person leaving it */
      const t = e.target;
      const later = f => setTimeout(() => { if (W.open) { f(); draw(); } });
      if (t.id === 'cw-rename' && C.rename) { const id = C.rename; later(() => { if (C.rename === id) saveRename(); }); }
      else if (t.id === 'py-name' && Y.draft !== null) { const id = Y.sel; later(() => { if (Y.sel === id) pyAct('rename'); }); }
      else if (t.dataset.pf && t.dataset.pf !== 'rule' && P.edit !== 'new' && P.draft[t.dataset.pf] !== undefined) { const k = t.dataset.pf; later(() => savePayField(k)); }
    });
    m.addEventListener('submit', e => {
      e.preventDefault();
      const f = e.target;
      if (f.dataset.cwForm === 'ask') return draw(submitAsk());
      if (f.dataset.pyRule) { pyAct('rule-add'); return draw('#py-rule-text'); }
      if (f.dataset.cwForm) { const key = f.querySelector('input').dataset.cwAdd; submitAdd(f); return draw(C.ask ? '#cw-hold' : f.dataset.cwForm === 'cat-additem' && !C.addingTo ? `[data-w="cat-additem"][data-id="${f.dataset.id}"]` : `[data-cw-add="${key}"]`); }
      if (f.dataset.pwForm === 'add') {
        const who = (P.draft.who || '').trim(), cents = applyEntry(P.draft.amount || '', 0), rule = P.draft.rule || HOW_OFTEN[0][0];
        if (!who) { P.err = { field: 'who', text: 'Enter a name, such as an employer.' }; return draw('#pf-name'); }
        if (cents === null || cents < 0) { P.err = { field: 'amount', text: 'Enter the amount of each pay.' }; return draw('#pf-amount'); }
        PAYS.push({ who, amount: cents, rule, perYear: HOW_OFTEN.find(([r]) => r === rule)[1], next: '2026-12-18', dates: ['2026-12-18'] });
        P.edit = null; P.draft = {}; P.err = null; toast(who + ' added'); pageRefresh(); draw('[data-w="pay-new"]');
      }
    });
    addEventListener('resize', () => { if (C.move) placeMoveTo(m); if (C.merge) placeMergeTo(m); });
  }

  /* The budget menu's three entries, and any other opener, carry data-win-open. */
  document.addEventListener('click', e => {
    const o = e.target.closest('[data-win-open]'); if (!o) return;
    e.preventDefault();
    setTimeout(() => openWin(o.dataset.winOpen, { back: $('#bm-side-btn') || $('#bm-page-btn') }));
  });

  /* ---------- the mock-up's flags ---------- */
  /* refused=items: Utilities (it holds line items) was moved to Living: Household. refused=money: Fuel was moved to
     Living: Groceries, which has transactions and allocations. refused=name: a new category Groceries was added to Later.
     refused=hidden: Holiday was renamed gym, the name of a hidden category. */
  function refusedState(kind) {
    if (kind === 'items') { C.found = 'utilities'; C.err = { at: 'utilities', text: 'Utilities holds line items of its own, so it cannot become a line item.' }; return '#cw-row-utilities'; }
    if (kind === 'money') { C.found = 'fuel'; C.err = { at: 'fuel', text: 'Groceries already has transactions or allocations, so it cannot hold line items.' }; return '#cw-row-fuel'; }
    if (kind === 'name') { C.adds['add:later'] = 'Groceries'; C.err = { at: 'add:later', text: nameRefusal('Groceries') }; return '[data-cw-add="add:later"]'; }
    if (kind === 'hidden') { C.rename = 'holiday'; C.draft = 'gym'; C.err = { at: 'holiday', text: nameRefusal('gym', 'holiday') }; return '#cw-rename'; }
    return null;
  }
  /* ask=add: a line item Fuel card was being added to Living: Groceries, which has transactions, allocations and a need.
     ask=move: Eating out was moved to Living: Groceries. ask=refused: as add, with Eating out typed as the name. */
  function askState(kind) {
    const groceries = find('groceries');
    if (!groceries || !['add', 'move', 'refused'].includes(kind)) return null;
    if (kind === 'move') { C.ask = { at: 'eating', parent: groceries, draft: '', item: find('eating') }; C.found = 'eating'; return '#cw-hold'; }
    C.addingTo = 'groceries'; C.adds['additem:groceries'] = 'Fuel card';
    C.ask = { at: 'additem:groceries', parent: groceries, draft: kind === 'refused' ? 'Eating out' : '', item: null };
    if (kind === 'refused') C.err = { at: 'ask', text: nameRefusal('Eating out') };
    return '#cw-hold';
  }
  document.addEventListener('DOMContentLoaded', () => {
    const q = new URLSearchParams(location.search), name = q.get('window');
    if (!TITLES[name]) return;
    W.wide = q.has('wide');
    if (q.get('payee')) Y.sel = q.get('payee');
    const at = q.get('at');
    openWin(name, { at });
    if (name !== 'categories') return;
    if (q.has('emptygroup')) GROUPS.push({ id: 'gifts', name: 'Gifts', items: [] });
    const mg = q.get('merge'), into = q.get('into');
    if (mg && find(mg)) {
      if (into && find(into)) { const p = mergePreview(find(mg), find(into)); if (p.refused) C.err = { at: mg, text: p.refused }; else C.mergeAsk = { id: mg, into, preview: p }; }
      else C.merge = { id: mg, q: '', active: 0 };
      draw(C.merge ? '#mg-q' : C.mergeAsk ? `[data-w="cat-merge"][data-id="${mg}"]` : `[data-w="mergeinto"][data-id="${mg}"]`);
      $(`#cw-row-${mg}`)?.scrollIntoView({ block: 'center' }); if (C.merge) placeMergeTo($('#win'));
      return;
    }
    if (q.has('emptygroup')) { draw('[data-w="grp-ask"][data-id="gifts"]'); $('#cw-grp-gifts')?.scrollIntoView({ block: 'center' }); return; }
    const focus = refusedState(q.get('refused')) || askState(q.get('ask')), mv = q.get('move');
    if (mv && find(mv)) { C.move = { id: mv, q: '', active: 0 }; C.move.active = firstFree(); C.found = null; }
    if (focus || mv) {
      draw(mv ? '#mt-q' : focus);
      const row = $(focus && focus.startsWith('#cw-row') ? focus : mv ? `#cw-row-${mv}` : focus === '#cw-hold' ? '#cw-hold' : `#cw-grp-later`);
      if (row) { row.scrollIntoView({ block: 'center' }); placeMoveTo($('#win')); }
      if (q.get('refused') === 'hidden') $('#cw-row-holiday')?.scrollIntoView({ block: 'center' });
    }
  });
})();
