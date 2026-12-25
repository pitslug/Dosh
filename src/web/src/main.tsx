import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { BrowserRouter } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import '@fontsource-variable/bricolage-grotesque/opsz.css';
import '@fontsource/instrument-sans/latin-400.css';
import '@fontsource/instrument-sans/latin-500.css';
import '@fontsource/instrument-sans/latin-600.css';
import './styles/tokens-and-layout.css';
import './styles/app.css';
import { App } from './App';
import { ApiError } from './api';
import { tidyOpenedAddress } from './openedAddress';
import { UntilInstalling } from './shell/InstallingScreen';
import { PhoneMove } from './shell/PhoneMove';
import { openedByTray } from './shell/updateInstall';

if (tidyOpenedAddress()) openedByTray(); // before anything reads the address

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      staleTime: 30_000,
      refetchOnWindowFocus: false,
      retry: (count, error) => !(error instanceof ApiError && error.status < 500) && count < 2,
    },
  },
});

const root = document.getElementById('app');
if (!root) throw new Error('Missing #app element');

createRoot(root).render(
  <StrictMode>
    <UntilInstalling>
      <QueryClientProvider client={queryClient}>
        {/* A phone at the bare address moves to the phone version, before the router sees the address (SPEC 4.44). */}
        <PhoneMove>
          <BrowserRouter>
            <App />
          </BrowserRouter>
        </PhoneMove>
      </QueryClientProvider>
    </UntilInstalling>
  </StrictMode>,
);
