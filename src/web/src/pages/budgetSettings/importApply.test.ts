import { describe, expect, it } from 'vitest';
import type { ImportReport } from '../../api/types';
import { applyRequest, type Shown } from './importApply';

// Apply sends what the preview on screen was made from, and nothing read from the live choice of plan (SPEC 4.11).
const report = { planHash: 'hash-of-the-preview', firstImport: true, applied: false } as ImportReport;
const shown = (over: Partial<Shown> = {}): Shown => ({ report, planId: 'plan-previewed', planName: 'Previewed', replace: false, choices: [], ...over });

describe('the Apply request', () => {
  it('takes the plan id and hash of the preview on screen, and the token given', () => {
    expect(applyRequest(shown(), 'fake-token')).toEqual({ token: 'fake-token', planId: 'plan-previewed', planHash: 'hash-of-the-preview' });
  });

  it('sends replaceAllocations only when the preview on screen was made with it', () => {
    expect(applyRequest(shown({ replace: true }), 't')).toEqual({ token: 't', planId: 'plan-previewed', planHash: 'hash-of-the-preview', replaceAllocations: true });
    expect(applyRequest(shown({ replace: false }), 't')).not.toHaveProperty('replaceAllocations');
  });

  it('sends the payment category choices the preview on screen was made with, and none when it had none', () => {
    const choices = [{ accountId: 'acct-car', categoryId: 'cat-repayments' }, { accountId: 'acct-card', categoryId: 'cat-fund' }];
    expect(applyRequest(shown({ choices }), 't')).toEqual({ token: 't', planId: 'plan-previewed', planHash: 'hash-of-the-preview', paymentCategories: choices });
    expect(applyRequest(shown({ choices: [] }), 't')).not.toHaveProperty('paymentCategories');
  });
});
