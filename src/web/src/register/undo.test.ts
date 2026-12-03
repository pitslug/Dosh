import { describe, expect, it } from 'vitest';
import { UNDO_TEXT } from '../labels';
import { aboutTransaction, dropStep, isTextEntry, nextStep, NO_STEPS, pushStep, stepDone, undoKeyOf, undoTitle, UNDO_KEEP, type UndoPair } from './undo';

const step = (id: string, order: number) => ({ id, label: `step ${id}`, order });
const ids = (list: readonly { id: string }[]) => list.map((s) => s.id);
const pushAll = (p: UndoPair, ...steps: ReturnType<typeof step>[]) => steps.reduce(pushStep, p);

describe('the undo stacks', () => {
  it('push a step on top of the undo stack', () => {
    const p = pushAll(NO_STEPS, step('a', 1), step('b', 2));
    expect(ids(p.undo)).toEqual(['a', 'b']);
    expect(nextStep(p, 'undo')?.id).toBe('b');
    expect(nextStep(p, 'redo')).toBeUndefined();
  });

  it('keep only the newest 5 steps', () => {
    expect(UNDO_KEEP).toBe(5);
    const p = pushAll(NO_STEPS, ...['a', 'b', 'c', 'd', 'e', 'f', 'g'].map((id, i) => step(id, i + 1)));
    expect(ids(p.undo)).toEqual(['c', 'd', 'e', 'f', 'g']);
  });

  it('clear the redo stack when a new step is pushed', () => {
    let p = pushAll(NO_STEPS, step('a', 1), step('b', 2));
    p = stepDone(p, 'b', 'undo');
    expect(ids(p.redo)).toEqual(['b']);
    p = pushStep(p, step('c', 3));
    expect(ids(p.redo)).toEqual([]);
    expect(ids(p.undo)).toEqual(['a', 'c']);
  });

  it('order steps by when their requests were sent, not when the answers came', () => {
    // b was sent first but answered last.
    const p = pushAll(NO_STEPS, step('a', 1), step('c', 3), step('b', 2));
    expect(ids(p.undo)).toEqual(['a', 'b', 'c']);
    expect(nextStep(p, 'undo')?.id).toBe('c');
  });

  it('drop a late answer that is older than the 5 kept', () => {
    const p = pushAll(NO_STEPS, ...['b', 'c', 'd', 'e', 'f'].map((id, i) => step(id, i + 2)), step('a', 1));
    expect(ids(p.undo)).toEqual(['b', 'c', 'd', 'e', 'f']);
  });

  it('move an undone step to the redo stack and a redone one back', () => {
    let p = pushAll(NO_STEPS, step('a', 1), step('b', 2));
    p = stepDone(p, 'b', 'undo');
    p = stepDone(p, 'a', 'undo');
    expect(ids(p.undo)).toEqual([]);
    expect(ids(p.redo)).toEqual(['b', 'a']);
    expect(nextStep(p, 'redo')?.id).toBe('a');
    p = stepDone(p, 'a', 'redo');
    expect(ids(p.undo)).toEqual(['a']);
    expect(ids(p.redo)).toEqual(['b']);
  });

  it('leave redo empty when the undone step was no longer on top, since a newer push cleared redo', () => {
    let p = pushAll(NO_STEPS, step('a', 1), step('b', 2));
    p = stepDone(p, 'a', 'undo');
    expect(ids(p.undo)).toEqual(['b']);
    expect(ids(p.redo)).toEqual([]);
  });

  it('drop one step from whichever stack holds it, leaving the rest', () => {
    let p = pushAll(NO_STEPS, step('a', 1), step('b', 2), step('c', 3));
    p = stepDone(p, 'c', 'undo');
    p = dropStep(p, 'b');
    expect(ids(p.undo)).toEqual(['a']);
    expect(ids(p.redo)).toEqual(['c']);
    p = dropStep(p, 'c');
    expect(ids(p.redo)).toEqual([]);
  });
});

describe('the undo keys', () => {
  const key = (k: string, mods: Partial<KeyboardEvent> = {}) => ({ key: k, ctrlKey: false, metaKey: false, shiftKey: false, altKey: false, repeat: false, ...mods });

  it('are Ctrl+Z to undo, Ctrl+Y and Ctrl+Shift+Z to redo', () => {
    expect(undoKeyOf(key('z', { ctrlKey: true }), false)).toBe('undo');
    expect(undoKeyOf(key('y', { ctrlKey: true }), false)).toBe('redo');
    expect(undoKeyOf(key('Z', { ctrlKey: true, shiftKey: true }), false)).toBe('redo');
  });

  it('take Cmd for Ctrl on a Mac', () => {
    expect(undoKeyOf(key('z', { metaKey: true }), true)).toBe('undo');
    expect(undoKeyOf(key('z', { metaKey: true, shiftKey: true }), true)).toBe('redo');
    expect(undoKeyOf(key('z', { ctrlKey: true }), true)).toBeNull();
    expect(undoKeyOf(key('z', { metaKey: true }), false)).toBeNull();
  });

  it('do nothing on a held key, with Alt, or without the modifier', () => {
    expect(undoKeyOf(key('z', { ctrlKey: true, repeat: true }), false)).toBeNull();
    expect(undoKeyOf(key('z', { ctrlKey: true, altKey: true }), false)).toBeNull();
    expect(undoKeyOf(key('z'), false)).toBeNull();
    expect(undoKeyOf(key('x', { ctrlKey: true }), false)).toBeNull();
  });
});

describe('isTextEntry', () => {
  const make = (html: string) => {
    const host = document.createElement('div');
    host.innerHTML = html;
    document.body.append(host);
    return host.firstElementChild as HTMLElement;
  };

  it('is false for a checkbox, a radio and a button, so a row’s checkbox never blocks the keys', () => {
    expect(isTextEntry(make('<input type="checkbox">'))).toBe(false);
    expect(isTextEntry(make('<input type="radio">'))).toBe(false);
    expect(isTextEntry(make('<input type="button">'))).toBe(false);
    expect(isTextEntry(make('<button>Undo</button>'))).toBe(false);
    expect(isTextEntry(make('<tr><td>row</td></tr>'))).toBe(false);
    expect(isTextEntry(document.body)).toBe(false);
    expect(isTextEntry(null)).toBe(false);
  });

  it('is true for a text input, a search box, a date, a textarea, a select and editable content', () => {
    expect(isTextEntry(make('<input type="text">'))).toBe(true);
    expect(isTextEntry(make('<input>'))).toBe(true);
    expect(isTextEntry(make('<input type="search">'))).toBe(true);
    expect(isTextEntry(make('<input type="date">'))).toBe(true);
    expect(isTextEntry(make('<textarea></textarea>'))).toBe(true);
    expect(isTextEntry(make('<select><option>a</option></select>'))).toBe(true);
    const editable = make('<div contenteditable="true">x</div>');
    // jsdom does not work out isContentEditable; the attribute is what a browser reads it from.
    expect(isTextEntry(editable)).toBe(true);
  });
});

describe('the words for a step', () => {
  const names = (id: string) => ({ savings: 'Savings' }[id]);
  it('name a transaction by payee and amount, or a transfer by its other account', () => {
    expect(aboutTransaction({ payeeName: 'Woolworths', amountCents: -4520, transferAccountId: null }, names)).toBe('Woolworths, $45.20');
    expect(aboutTransaction({ payeeName: null, amountCents: -20000, transferAccountId: 'savings' }, names)).toBe('a transfer to Savings, $200.00');
    expect(aboutTransaction({ payeeName: null, amountCents: 20000, transferAccountId: 'savings' }, names)).toBe('a transfer from Savings, $200.00');
    expect(aboutTransaction({ payeeName: null, amountCents: 100, transferAccountId: null }, names)).toBe('a transaction, $1.00');
  });

  it('use the spec’s wording for allocations, with the server’s count', () => {
    expect(UNDO_TEXT.setTo('Groceries', '$450.00', 'December')).toBe('Groceries set to $450.00 in December');
    expect(UNDO_TEXT.funded(4, 'December')).toBe('funded 4 categories in December');
    expect(UNDO_TEXT.funded(1, 'December')).toBe('funded 1 category in December');
    expect(UNDO_TEXT.funded(2, 'December', 'Holiday')).toBe('funded 2 categories from Holiday in December');
    expect(UNDO_TEXT.bulkCategory(3)).toBe('gave 3 a category');
    expect(UNDO_TEXT.markedIncome('Pay, Alex, $7,900.00')).toBe('marked Pay, Alex, $7,900.00 as income');
  });
});

describe('the button title', () => {
  it('names the step and the key', () => {
    expect(undoTitle('undo', step('a', 1), null, false)).toBe('Undo step a (Ctrl+Z)');
    expect(undoTitle('redo', step('a', 1), null, false)).toBe('Redo step a (Ctrl+Y)');
    expect(undoTitle('undo', step('a', 1), null, true)).toBe('Undo step a (Cmd+Z)');
    expect(undoTitle('redo', step('a', 1), null, true)).toBe('Redo step a (Cmd+Shift+Z)');
  });

  it('says why it is blocked, or that there is nothing to do', () => {
    expect(undoTitle('undo', step('a', 1), 'Save or cancel the row first', false)).toBe('Save or cancel the row first');
    expect(undoTitle('redo', undefined, null, false)).toBe('Nothing to redo');
  });
});
