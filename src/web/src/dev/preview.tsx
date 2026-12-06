import { lazy, Suspense } from 'react';

// `import.meta.env.VITE_USE_FIXTURES` is replaced at build time, so in a production
// build these are null and the dynamic import of the fixtures switches is never
// emitted. `npm run build` checks that no fixture text reaches dist.
const inFixtures = import.meta.env.VITE_USE_FIXTURES === 'true';

const CaseSwitch = inFixtures ? lazy(() => import('./FixturePreview').then((m) => ({ default: m.SignInCaseSwitch }))) : null;
const SetupSwitch = inFixtures ? lazy(() => import('./FixturePreview').then((m) => ({ default: m.SignInSetupSwitch }))) : null;
const BankFeedSwitch = inFixtures ? lazy(() => import('./FixturePreview').then((m) => ({ default: m.BankFeedStateSwitch }))) : null;
const ViewerSwitch = inFixtures ? lazy(() => import('./FixturePreview').then((m) => ({ default: m.SettingsViewerSwitch }))) : null;

/** The sign-in page's set-up switch, in fixtures mode only. */
export function SignInCasePreview({ onChange }: { onChange: () => void }) {
  return CaseSwitch ? <Suspense fallback={null}><CaseSwitch onChange={onChange} /></Suspense> : null;
}

/** The Single sign-on section's set-up switch, in fixtures mode only. */
export function SignInSetupPreview({ onChange }: { onChange: () => void }) {
  return SetupSwitch ? <Suspense fallback={null}><SetupSwitch onChange={onChange} /></Suspense> : null;
}

/** The Bank feed section's state switch, in fixtures mode only. */
export function BankFeedPreview() {
  return BankFeedSwitch ? <Suspense fallback={null}><BankFeedSwitch /></Suspense> : null;
}

/** Settings: who to preview as, in fixtures mode only. */
export function SettingsViewerPreview() {
  return ViewerSwitch ? <Suspense fallback={null}><ViewerSwitch /></Suspense> : null;
}
