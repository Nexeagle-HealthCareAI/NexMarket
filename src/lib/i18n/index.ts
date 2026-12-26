'use client';

import { useSyncExternalStore } from 'react';
import { hi } from './hi';
import { bn } from './bn';

/**
 * The app's words in English, Hindi or Bengali. English text is the key: `t('Save')` shows "सहेजें" in Hindi and
 * "সংরক্ষণ" in Bengali, and the English when a phrase has no translation yet, so screens can be translated one at a
 * time. Names, numbers and what patients wrote are never translated. Each person picks their own language; it is kept
 * on this browser and with their account.
 */
export type Lang = 'en' | 'hi' | 'bn';
export const LANGS: { key: Lang; label: string; short: string }[] = [
  { key: 'en', label: 'English', short: 'EN' },
  { key: 'hi', label: 'हिन्दी', short: 'हि' },
  { key: 'bn', label: 'বাংলা', short: 'বা' },
];

const DICTS: Record<Lang, Record<string, string>> = { en: {}, hi, bn };
const KEY = 'nx-lang';
const listeners = new Set<() => void>();
let current: Lang | null = null;

function read(): Lang {
  if (current) return current;
  try { const v = localStorage.getItem(KEY); if (v === 'hi' || v === 'bn' || v === 'en') current = v; } catch { /* storage blocked: English */ }
  return current ?? 'en';
}

export function setLang(l: Lang) {
  current = l;
  try { localStorage.setItem(KEY, l); } catch { /* still switches for this visit */ }
  if (typeof document !== 'undefined') document.documentElement.lang = l;
  listeners.forEach((fn) => fn());
}

export function getLang(): Lang { return typeof window === 'undefined' ? 'en' : read(); }

/** The words for one English phrase, with {name} holes filled from vars. */
export function tr(lang: Lang, en: string, vars?: Record<string, string | number>): string {
  let s = DICTS[lang][en] ?? en;
  if (vars) for (const [k, v] of Object.entries(vars)) s = s.split(`{${k}}`).join(String(v));
  return s;
}

/** The words for one English phrase in the current language, for use while rendering (the component calls useLang so it re-renders on a switch). */
export function t(en: string, vars?: Record<string, string | number>): string { return tr(rendering, en, vars); }

/** The language of the render in progress: English while the page is first drawn on the server and hydrated. */
let rendering: Lang = 'en';

/** Re-renders this component when the person switches language, and sets the language t() uses. */
export function useLang(): Lang {
  const l = useSyncExternalStore(
    (fn) => { listeners.add(fn); return () => { listeners.delete(fn); }; },
    () => read(),
    () => 'en' as Lang,
  );
  // eslint-disable-next-line react-hooks/globals -- one language for the whole app; t() reads it during the same render
  rendering = l;
  return l;
}

/** The current language, and `t` for it. Re-renders when the person switches. */
export function useT(): { lang: Lang; t: (en: string, vars?: Record<string, string | number>) => string } {
  const lang = useSyncExternalStore(
    (fn) => { listeners.add(fn); return () => { listeners.delete(fn); }; },
    () => read(),
    () => 'en' as Lang,
  );
  // eslint-disable-next-line react-hooks/globals -- as in useLang
  rendering = lang;
  return { lang, t: (en, vars) => tr(lang, en, vars) };
}
