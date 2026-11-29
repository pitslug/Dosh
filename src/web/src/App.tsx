import { Navigate, Route, Routes, useLocation } from 'react-router-dom';
import { ToastProvider } from './ui/Toast';
import { AppShell } from './shell/AppShell';
import { SignInPage } from './pages/SignInPage';
import { BudgetPage } from './pages/budget/BudgetPage';
import { AccountPage, FirstAccountRedirect } from './pages/account/AccountPage';
import { SIGN_IN_PATH } from './api/http';
import { useDocumentTitle } from './queries';

/** The client's earlier sign-in path, kept so old links and bookmarks still work. */
function OldSignInPath() {
  const { search } = useLocation();
  return <Navigate to={SIGN_IN_PATH + search} replace />;
}

export function App() {
  useDocumentTitle();
  return (
    <ToastProvider>
      <Routes>
        <Route path={SIGN_IN_PATH} element={<SignInPage />} />
        <Route path="/sign-in" element={<OldSignInPath />} />
        <Route element={<AppShell />}>
          <Route path="/budget" element={<BudgetPage />} />
          <Route path="/accounts" element={<FirstAccountRedirect />} />
          <Route path="/accounts/:accountId" element={<AccountPage />} />
        </Route>
        <Route path="*" element={<Navigate to="/budget" replace />} />
      </Routes>
    </ToastProvider>
  );
}
