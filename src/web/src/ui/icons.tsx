// Icons from the mock-ups. All decorative: the control beside them carries the name.

const svg = { viewBox: '0 0 16 16', width: 15, height: 15, 'aria-hidden': true } as const;
const stroke = { fill: 'none', stroke: 'currentColor', strokeWidth: 1.8, strokeLinecap: 'round', strokeLinejoin: 'round' } as const;

export const PencilIcon = () => (
  <svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true">
    <path d="M3 13l.6-2.9L11 2.7l2.3 2.3-7.4 7.4L3 13z" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinejoin="round" />
  </svg>
);

export const PadlockIcon = () => (
  <svg viewBox="0 0 12 12" width="11" height="11" aria-hidden="true">
    <rect x="2.5" y="5.5" width="7" height="5" rx="1" fill="currentColor" />
    <path d="M4 5.5V4a2 2 0 0 1 4 0v1.5" fill="none" stroke="currentColor" strokeWidth="1.4" />
  </svg>
);

/** Two links of a chain: a typed row matched with a bank transaction (SPEC 4.19; mockups/register.html). */
export const LinkIcon = () => (
  <svg viewBox="0 0 16 16" width="13" height="13" aria-hidden="true">
    <path d="M6.5 9.5l3-3M7.2 4.6l1.1-1.1a2.6 2.6 0 0 1 3.7 3.7l-1.1 1.1M8.8 11.4l-1.1 1.1a2.6 2.6 0 0 1-3.7-3.7l1.1-1.1" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
  </svg>
);

export const FilterIcon = () => <svg {...svg}><path d="M2 3.5h12M4.5 8h7M7 12.5h2" {...stroke} /></svg>;
export const ImportIcon = () => <svg {...svg}><path d="M8 2v8M4.8 7 8 10.2 11.2 7M2.5 13.5h11" {...stroke} /></svg>;
export const UndoIcon = () => <svg {...svg}><path d="M5.5 3 2.5 6l3 3M2.5 6h6.5a3.5 3.5 0 0 1 0 7H6" {...stroke} /></svg>;
export const RedoIcon = () => <svg {...svg}><path d="M10.5 3l3 3-3 3M13.5 6H7a3.5 3.5 0 0 0 0 7h3" {...stroke} /></svg>;
/** The small cross on a clear button (a filter's, the selection's). */
export const CloseIcon = () => (
  <svg viewBox="0 0 12 12" width="10" height="10" aria-hidden="true">
    <path d="M3 3l6 6M9 3l-6 6" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" />
  </svg>
);
/** A small "i" in a ring: the button that opens an explanation (`InfoTip`; mockups/assets/infotip.js draws the same). */
export const InfoIcon = () => (
  <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true">
    <circle cx="8" cy="8" r="6.6" fill="none" stroke="currentColor" strokeWidth="1.4" />
    <path d="M8 7.2v4.3" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinecap="round" />
    <circle cx="8" cy="4.9" r="1" fill="currentColor" />
  </svg>
);
export const AddIcon =() => <svg {...svg}><path d="M8 3v10M3 8h10" {...stroke} strokeWidth={2} /></svg>;
/** The show-password eye (`PasswordInput`; mockups/assets/common.js draws the same), and the eye struck through while shown. */
export const EyeIcon = () => (
  <svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true">
    <path d="M1.5 8S3.9 3.5 8 3.5 14.5 8 14.5 8 12.1 12.5 8 12.5 1.5 8 1.5 8z" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinejoin="round" />
    <circle cx="8" cy="8" r="2" fill="none" stroke="currentColor" strokeWidth="1.5" />
  </svg>
);
export const EyeOffIcon = () => (
  <svg viewBox="0 0 16 16" width="16" height="16" aria-hidden="true">
    <path d="M1.5 8S3.9 3.5 8 3.5 14.5 8 14.5 8 12.1 12.5 8 12.5 1.5 8 1.5 8z" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinejoin="round" />
    <circle cx="8" cy="8" r="2" fill="none" stroke="currentColor" strokeWidth="1.5" />
    <path d="M2.5 2.5l11 11" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
  </svg>
);
