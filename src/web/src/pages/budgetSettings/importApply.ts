import type { ImportApplyRequest, ImportPaymentCategoryChoice, ImportReport } from '../../api/types';

/**
 * The preview on screen: the report, and everything Apply sends with it except the token (the plan's id, the allocations
 * option and the payment category choices it was previewed with), plus the plan's name for the labels. Apply and every
 * label read only this.
 */
export interface Shown { report: ImportReport; planId: string; planName: string; replace: boolean; choices: ImportPaymentCategoryChoice[] }

/** How long an Apply may go unanswered before the dialog gives up on it and says it may or may not have been applied. */
export const APPLY_TIMEOUT_MS = 5 * 60 * 1000;

/** The Apply request for the preview on screen: built from `Shown` and the token alone, never the live choice of plan. */
export function applyRequest(shown: Shown, token: string): ImportApplyRequest {
  return {
    token, planId: shown.planId, planHash: shown.report.planHash,
    ...(shown.replace ? { replaceAllocations: true } : {}),
    ...(shown.choices.length > 0 ? { paymentCategories: shown.choices } : {}),
  };
}
