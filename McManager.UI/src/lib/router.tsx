import { createContext, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import type { Role } from '../data/mock';

// Tiny hash router: #/path/parts?role=player&d=D-30&s=state
export interface Route { path: string[]; q: URLSearchParams }

function parse(): Route {
  const raw = window.location.hash.replace(/^#/, '') || '/home';
  const [p, qs] = raw.split('?');
  return { path: p.split('/').filter(Boolean), q: new URLSearchParams(qs ?? '') };
}

interface Nav {
  route: Route;
  go: (to: string, opts?: { keep?: boolean }) => void;
  setQ: (key: string, value: string | null) => void;
  openDialog: (id: string, extra?: Record<string, string>) => void;
  closeDialog: () => void;
  role: Role;
  setRole: (r: Role) => void;
  theme: 'light' | 'dark';
  setTheme: (t: 'light' | 'dark') => void;
}

const Ctx = createContext<Nav | null>(null);

export function RouterProvider({ children }: { children: ReactNode }) {
  const [route, setRoute] = useState<Route>(parse);
  useEffect(() => {
    const on = () => setRoute(parse());
    window.addEventListener('hashchange', on);
    return () => window.removeEventListener('hashchange', on);
  }, []);

  const theme = (route.q.get('theme') as 'light' | 'dark') || (localStorage.getItem('mcm-theme') as 'light' | 'dark') || 'light';
  useEffect(() => {
    document.documentElement.classList.toggle('dark', theme === 'dark');
    document.documentElement.classList.toggle('light', theme !== 'dark');
    document.documentElement.dataset.theme = theme;
  }, [theme]);

  const nav = useMemo<Nav>(() => {
    const write = (path: string[], q: URLSearchParams) => {
      const qs = q.toString();
      window.location.hash = '/' + path.join('/') + (qs ? '?' + qs : '');
    };
    const sticky = (q: URLSearchParams) => {
      const n = new URLSearchParams();
      for (const k of ['role', 'theme']) { const v = route.q.get(k); if (v) n.set(k, v); }
      q.forEach((v, k) => n.set(k, v));
      return n;
    };
    return {
      route,
      go: (to, opts) => {
        const [p, qs] = to.replace(/^#?\/?/, '').split('?');
        const q = sticky(new URLSearchParams(qs ?? ''));
        if (opts?.keep) route.q.forEach((v, k) => { if (!q.has(k)) q.set(k, v); });
        write(p.split('/').filter(Boolean), q);
      },
      setQ: (k, v) => { const q = new URLSearchParams(route.q); if (v === null) q.delete(k); else q.set(k, v); write(route.path, q); },
      openDialog: (id, extra) => { const q = new URLSearchParams(route.q); q.set('d', id); if (extra) Object.entries(extra).forEach(([k, v]) => q.set(k, v)); write(route.path, q); },
      closeDialog: () => { const q = new URLSearchParams(route.q); q.delete('d'); q.delete('dx'); q.delete('ds'); q.delete('df'); write(route.path, q); },
      role: (route.q.get('role') as Role) || 'owner',
      setRole: (r) => { const q = new URLSearchParams(route.q); q.set('role', r); write(route.path, q); },
      theme,
      setTheme: (t) => { localStorage.setItem('mcm-theme', t); const q = new URLSearchParams(route.q); q.set('theme', t); write(route.path, q); },
    };
  }, [route, theme]);

  return <Ctx.Provider value={nav}>{children}</Ctx.Provider>;
}

export function useNav() {
  const v = useContext(Ctx);
  if (!v) throw new Error('useNav outside RouterProvider');
  return v;
}

/** Link-ish helper: returns an href for a route that keeps role/theme. */
export function useHref() {
  const { route } = useNav();
  return (to: string) => {
    const [p, qs] = to.replace(/^#?\/?/, '').split('?');
    const q = new URLSearchParams(qs ?? '');
    for (const k of ['role', 'theme']) { const v = route.q.get(k); if (v && !q.has(k)) q.set(k, v); }
    const s = q.toString();
    return '#/' + p + (s ? '?' + s : '');
  };
}
