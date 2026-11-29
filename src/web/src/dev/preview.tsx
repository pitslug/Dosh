import { lazy, Suspense } from 'react';

// `import.meta.env.VITE_USE_FIXTURES` is replaced at build time, so in a production
// build these are null and the dynamic import of the fixtures switches is never
// emitted. `npm run build` checks that no fixture text reaches dist.
const inFixtures = import.meta.env.VITE_USE_FIXTURES === 'true';

const CaseSwitch = inFixtures ? lazy(() => import('./FixturePreview').then((m) => ({ default: m.SignInCaseSwitch }))) : null;
const SetupSwitch = inFixtures ? lazy(() => import('./FixturePreview').then((m) => ({ default: m.SignInSetupSwitch }))) : null;

/** The sign-in page's set-up switch, in fixtures mode only. */
export function SignInCasePreview({ onChange }: { onChange: () => void }) {
  return CaseSwitch ? <Suspense fallback={null}><CaseSwitch onChange={onChange} /></Suspense> : null;
}

/** The Signing in tab's set-up switch, in fixtures mode only. */
export function SignInSetupPreview({ onChange }: { onChange: () => void }) {
  return SetupSwitch ? <Suspense fallback={null}><SetupSwitch onChange={onChange} /></Suspense> : null;
}
