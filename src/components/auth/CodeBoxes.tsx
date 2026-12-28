'use client';

import { useEffect, useRef } from 'react';
import { t } from '@/lib/i18n';

/** Six boxes for a 6-digit code (authenticator or sign-up): typing moves on, Backspace moves back, a pasted code fills them all. */
export default function CodeBoxes({ value, onChange, autoFocus = true }: { value: string; onChange: (v: string) => void; autoFocus?: boolean }) {
  const digits = value.replace(/\D/g, '').slice(0, 6).padEnd(6, ' ').split('');
  const refs = useRef<(HTMLInputElement | null)[]>([]);
  useEffect(() => { if (autoFocus) refs.current[0]?.focus(); }, [autoFocus]);
  const put = (i: number, d: string) => {
    const next = digits.slice();
    next[i] = d || ' ';
    onChange(next.join('').replace(/\s+$/, ''));
  };
  return (
    <div className="ln-code" role="group" aria-label={t('6-digit code')}>
      {digits.map((d, i) => (
        <input key={i} ref={(el) => { refs.current[i] = el; }} id={i === 0 ? 'code-input' : undefined}
          inputMode="numeric" autoComplete={i === 0 ? 'one-time-code' : 'off'} maxLength={6} aria-label={`${t('Digit')} ${i + 1}`}
          value={d.trim()}
          onChange={(e) => {
            const v = e.target.value.replace(/\D/g, '');
            if (v.length > 1) { onChange((digits.slice(0, i).join('').replace(/\s/g, '') + v).slice(0, 6)); refs.current[Math.min(5, i + v.length)]?.focus(); return; }
            put(i, v);
            if (v && i < 5) refs.current[i + 1]?.focus();
          }}
          onKeyDown={(e) => { if (e.key === 'Backspace' && !d.trim() && i > 0) { put(i - 1, ''); refs.current[i - 1]?.focus(); e.preventDefault(); } }}
          onPaste={(e) => { const v = e.clipboardData.getData('text').replace(/\D/g, '').slice(0, 6); if (v) { e.preventDefault(); onChange(v); refs.current[Math.min(5, v.length)]?.focus(); } }} />
      ))}
    </div>
  );
}
