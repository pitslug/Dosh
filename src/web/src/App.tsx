import { Navigate, Route, Routes, useLocation } from 'react-router-dom';
import { ToastProvider } from './ui/Toast';
import { UndoProvider } from './shell/UndoProvider';
import { AppShell, SettingsFrame } from './shell/AppShell';
import { BudgetFrame } from './shell/BudgetFrame';
import { OpenBudget } from './shell/OpenBudget';
import { SignInPage } from './pages/SignInPage';
import { BudgetPage } from './pages/budget/BudgetPage';
import { AccountPage, FirstAccountRedirect } from './pages/account/AccountPage';
import { AllAccountsPage } from './pages/allAccounts/AllAccountsPage';
import { SIGN_IN_PATH } from './api/http';
import { useDocumentTitle } from './queries';
import { JoinPage } from './pages/JoinPage';
import { SettingsPage } from './pages/settings/SettingsPage';
import { BudgetSettingsPage } from './pages/budgetSettings/BudgetSettingsPage';
import { LoanSimulatorPage } from './loanSimulator/LoanSimulatorPage';
import { ReportsPage } from './reports/ReportsPage';
import { JOIN_PATH, SETTINGS_PATH } from './settings/logic';

/** The client's earlier sign-in path, kept so old links and bookmarks still work. */
function OldSignInPath() {
  const { search } = useLocation();
  return <Navigate to={SIGN_IN_PATH + search} replace />;
}

/**
 * Budget pages, the budget's own settings among them, live under `/b/{budgetId}` (SPEC 4.10). `/`, `/budget` and `/accounts` (and an old account link)
 * open the last-opened budget, or the first by name.
 */
export function App() {
  useDocumentTitle();
  return (
    <ToastProvider>
      <UndoProvider>
        <Routes>
          <Route path={SIGN_IN_PATH} element={<SignInPage />} />
          <Route path="/sign-in" element={<OldSignInPath />} />
          <Route path={JOIN_PATH} element={<JoinPage />} />
          <Route element={<AppShell />}>
            <Route path="/" element={<OpenBudget page="budget" />} />
            <Route path="/budget" element={<OpenBudget page="budget" />} />
            <Route path="/accounts" element={<OpenBudget page="accounts" />} />
            <Route path="/accounts/:accountId" element={<OpenBudget page="accounts" />} />
            <Route path="/b/:budgetId" element={<BudgetFrame />}>
              <Route index element={<Navigate to="budget" replace />} />
              <Route path="budget" element={<BudgetPage />} />
              <Route path="accounts" element={<FirstAccountRedirect />} />
              <Route path="accounts/all" element={<AllAccountsPage />} />
              <Route path="accounts/:accountId" element={<AccountPage />} />
              <Route path="settings" element={<BudgetSettingsPage />} />
              <Route path="loan-simulator" element={<LoanSimulatorPage />} />
              <Route path="reports" element={<ReportsPage />} />
              <Route path="reports/:tab" element={<ReportsPage />} />
            </Route>
            <Route element={<SettingsFrame />}>
              <Route path={SETTINGS_PATH} element={<SettingsPage />} />
            </Route>
          </Route>
          <Route path="*" element={<Navigate to="/" replace />} />
        </Routes>
      </UndoProvider>
    </ToastProvider>
  );
}
