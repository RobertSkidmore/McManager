/* Borderless full screen for the desktop app: F11 or Settings → Appearance. Remembered between launches. */
import { getCurrentWindow } from '@tauri-apps/api/window';
import { useSyncExternalStore } from 'react';

const KEY = 'mcm-fullscreen';
let on = localStorage.getItem(KEY) === '1';
const subs = new Set<() => void>();

export async function setFullscreen(v: boolean) {
  on = v;
  localStorage.setItem(KEY, v ? '1' : '0');
  subs.forEach((f) => f());
  try { await getCurrentWindow().setFullscreen(v); } catch { /* not in the desktop app */ }
}

export const toggleFullscreen = () => setFullscreen(!on);

/** At startup: put the window back the way it was left. */
export function restoreFullscreen() {
  if (on) void setFullscreen(true);
}

export function useFullscreen() {
  return useSyncExternalStore((f) => { subs.add(f); return () => subs.delete(f); }, () => on);
}
