import '@fontsource-variable/inter';
import '@fontsource-variable/jetbrains-mono';
import './styles.css';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { RouterProvider } from './lib/router';
import { App } from './App';
import { startLive } from './real/live';
import { restoreFullscreen } from './real/fullscreen';

// Inside the desktop app, start at the real start page (setup or your server).
if ('__TAURI_INTERNALS__' in window && !window.location.hash) window.location.hash = '#/real';
// …and fill the dashboard with real data from this PC's McManager service.
if ('__TAURI_INTERNALS__' in window) { void startLive(); restoreFullscreen(); }

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <RouterProvider>
      <App />
    </RouterProvider>
  </StrictMode>,
);
