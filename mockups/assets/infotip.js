/* The "i" that opens a short explanation (owner, 13 December 2026), as src/web/src/ui/InfoTip.tsx does it. Any page that
   links this file gets it for every button of this shape, drawn now or later:

   <button type="button" class="infotip" aria-label="About LVR" title="About LVR" aria-expanded="false" aria-controls="tip-lvr">
     <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true"><circle cx="8" cy="8" r="6.6" fill="none" stroke="currentColor" stroke-width="1.4"/><path d="M8 7.2v4.3" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round"/><circle cx="8" cy="4.9" r="1" fill="currentColor"/></svg>
   </button><span class="infotip-pop" id="tip-lvr" hidden><span>First short paragraph.</span><span>Second.</span></span>

   A click (or Enter or Space) opens and closes it, never a hover. Escape closes it with the focus on the button and is
   preventDefault-ed, so a window around it stays open. A press outside, a page scroll or a resize closes it. A held key
   does nothing. The tip sits under the button, or above it when there is more room there, inside the window. */
(() => {
  const tipOf = b => document.getElementById(b.getAttribute('aria-controls'));
  function place(box, pop) {
    const r = box.getBoundingClientRect();
    const below = innerHeight - r.bottom - 12, above = r.top - 12;
    const w = pop.offsetWidth, h = pop.offsetHeight;
    pop.style.left = `${Math.max(8, Math.min(r.left, innerWidth - w - 8))}px`;
    pop.style.top = `${h <= below || below >= above ? r.bottom + 2 : r.top - 2 - h}px`;
  }
  function setOpen(b, open) {
    const pop = tipOf(b);
    if (!pop) return;
    b.setAttribute('aria-expanded', String(open));
    pop.hidden = !open;
    if (open) place(b, pop);
  }
  const openOnes = () => [...document.querySelectorAll('button.infotip[aria-expanded="true"]')];
  const closeAll = () => openOnes().forEach(b => setOpen(b, false));

  document.addEventListener('click', e => {
    const b = e.target instanceof Element && e.target.closest('button.infotip');
    if (b) { setOpen(b, b.getAttribute('aria-expanded') !== 'true'); return; }
    // A click on a tip's words never reaches a label around it; a link still works.
    if (e.target instanceof Element && e.target.closest('.infotip-pop') && !e.target.closest('a')) e.preventDefault();
  });
  document.addEventListener('keydown', e => {
    if (!(e.target instanceof Element)) return;
    const pop = e.target.closest('.infotip-pop');
    const b = e.target.closest('button.infotip') || (pop && document.querySelector(`button.infotip[aria-controls="${pop.id}"]`));
    if (!b) return;
    if ((e.key === 'Enter' || e.key === ' ') && e.repeat) { e.preventDefault(); return; }
    if (e.key === 'Escape' && b.getAttribute('aria-expanded') === 'true') { e.preventDefault(); setOpen(b, false); b.focus(); }
  }, true);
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
