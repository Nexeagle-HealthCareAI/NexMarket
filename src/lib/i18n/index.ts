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

/** The current language, and `t` for it. Re-renders when the person switches. */
export function useT(): { lang: Lang; t: (en: string, vars?: Record<string, string | number>) => string } {
  const lang = useSyncExternalStore(
    (fn) => { listeners.add(fn); return () => { listeners.delete(fn); }; },
    () => read(),
    () => 'en' as Lang,
  );
  return { lang, t: (en, vars) => tr(lang, en, vars) };
}
