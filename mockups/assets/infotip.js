/* The "i" that opens a short explanation (owner, 13 December 2026), as src/web/src/ui/InfoTip.tsx does it. Any page that
   links this file gets it for every button of this shape, drawn now or later:

   <button type="button" class="infotip" aria-label="About LVR" title="About LVR" aria-expanded="false" aria-controls="tip-lvr">
     <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><circle cx="8" cy="8" r="6.6" fill="none" stroke="currentColor" stroke-width="1.4"/><path d="M8 7.2v4.3" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/><circle cx="8" cy="4.9" r="1" fill="currentColor"/></svg>
   </button><span class="infotip-pop" id="tip-lvr" hidden><span>First short paragraph.</span><span>Second.</span></span>

   A tip carries words only, never a link or another control. Never put the "i" inside a button, a link or a label; put
   it after them. A click (or Enter or Space) opens and closes it, never a hover, and a click on the "i" or the tip
   reaches nothing around it. Escape closes it with the focus on the button and is preventDefault-ed, so a window around
   it stays open. A press outside, a page scroll or a resize closes it (the focus goes to the button if it was in the
   tip), and so does the focus leaving for something outside. A held key does nothing. The tip sits under the button, or
   above it when there is more room there, held 8 px inside the window; a tip taller than the window scrolls. */
(() => {
  if (window.__infotip) return; // loaded once per page, however many loaders ask for it
  window.__infotip = true;
  const tipOf = b => document.getElementById(b.getAttribute('aria-controls'));
  const buttonOf = pop => document.querySelector(`button.infotip[aria-controls="${pop.id}"]`);
  function place(box, pop) {
    const r = box.getBoundingClientRect();
    const below = innerHeight - r.bottom - 12, above = r.top - 12;
    const w = pop.offsetWidth, h = pop.offsetHeight;
    pop.style.left = `${Math.max(8, Math.min(r.left, innerWidth - w - 8))}px`;
    const top = h <= below || below >= above ? r.bottom + 2 : r.top - 2 - h;
    pop.style.top = `${Math.max(8, Math.min(top, innerHeight - h - 8))}px`;
  }
  function setOpen(b, open) {
    const pop = tipOf(b);
    if (!pop) return;
    if (!open && pop.contains(document.activeElement)) b.focus();
    b.setAttribute('aria-expanded', String(open));
    pop.hidden = !open;
    if (open) place(b, pop);
  }
  const openOnes = () => [...document.querySelectorAll('button.infotip[aria-expanded="true"]')];
  const closeAll = () => openOnes().forEach(b => setOpen(b, false));

  // In the capture phase, so nothing around it can stop the toggle, and nothing around it hears the click.
  document.addEventListener('click', e => {
    if (!(e.target instanceof Element)) return;
    const b = e.target.closest('button.infotip');
    if (b) { e.stopPropagation(); setOpen(b, b.getAttribute('aria-expanded') !== 'true'); return; }
    if (e.target.closest('.infotip-pop')) { e.preventDefault(); e.stopPropagation(); }
  }, true);
  document.addEventListener('keydown', e => {
    if (!(e.target instanceof Element)) return;
    const pop = e.target.closest('.infotip-pop');
    const b = e.target.closest('button.infotip') || (pop && buttonOf(pop));
    if (!b) return;
    if ((e.key === 'Enter' || e.key === ' ') && e.repeat) { e.preventDefault(); return; }
    if (e.key === 'Escape' && b.getAttribute('aria-expanded') === 'true') { e.preventDefault(); setOpen(b, false); b.focus(); }
  }, true);
  // The focus leaving for something outside closes it; leaving for nowhere (a press on the words) does not.
  document.addEventListener('focusout', e => {
    if (!(e.target instanceof Element) || !(e.relatedTarget instanceof Node)) return;
    const pop = e.target.closest('.infotip-pop');
    const b = e.target.closest('button.infotip') || (pop && buttonOf(pop));
    if (!b || b.getAttribute('aria-expanded') !== 'true') return;
    const tip = tipOf(b);
    if (b.contains(e.relatedTarget) || (tip && tip.contains(e.relatedTarget))) return;
    setOpen(b, false);
  });
  document.addEventListener('mousedown', e => {
    for (const b of openOnes()) {
      const pop = tipOf(b);
      if (!(e.target instanceof Node && (b.contains(e.target) || (pop && pop.contains(e.target))))) setOpen(b, false);
    }
  }, true);
  document.addEventListener('scroll', e => {
    if (!(e.target instanceof Element && e.target.closest('.infotip-pop'))) closeAll();
  }, true);
  addEventListener('resize', closeAll);
})();
