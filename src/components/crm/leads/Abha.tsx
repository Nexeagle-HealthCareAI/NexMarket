'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError } from '@/components/crm/ui';
import { useT, useLang } from '@/lib/i18n';

/** "Health ID (ABHA)" in a lead's panel: the 14-digit number and the address, typed from the patient's card with their yes. */
export function AbhaCard({ leadId, number, address, consentAt, editable, onSaved, toast }: {
  leadId: string; number?: string | null; address?: string | null; consentAt?: string | null; editable: boolean; onSaved: () => void; toast: (m: string) => void;
}) {
  useLang();
  const { t } = useT();
  const [open, setOpen] = useState(false);
  const [num, setNum] = useState(number ?? '');
  const [addr, setAddr] = useState(address ?? '');
  const [consent, setConsent] = useState(!!consentAt);
  const [err, setErr] = useState<{ field?: string; message: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const digits = num.replace(/\D/g, '');
  const live = digits.length > 0 && digits.length !== 14 ? t('That’s {n} digits; an ABHA number has 14.', { n: digits.length }) : null;

  const save = async () => {
    setBusy(true); setErr(null);
    try { await crm.put(`/api/v1/leads/${leadId}/abha`, { number: num, address: addr, consent }); toast(t('Saved.')); setOpen(false); onSaved(); }
    catch (e) {
      const msg = friendlyError(e);
      setErr({ message: msg, field: /14|digits/.test(msg) ? 'number' : /@abdm|address/.test(msg) ? 'address' : /agreed/.test(msg) ? 'consent' : undefined });
    } finally { setBusy(false); }
  };

  if (!open) {
    return (
      <div className="ld-fact ab-fact">
        <span>{t('Health ID (ABHA)')}</span>
        <span className="ab-val">{number || address ? [number, address].filter(Boolean).join(' · ') : <span className="crm-sub">{t('Not added')}</span>}</span>
        {editable && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => { setNum(number ?? ''); setAddr(address ?? ''); setConsent(!!consentAt); setOpen(true); }}>{number || address ? t('Change') : t('Add')}</button>}
      </div>
    );
  }
  return (
    <div className="ld-fact ab-fact is-open">
      <span>{t('Health ID (ABHA)')}</span>
      <div className="ab-grid">
        <label className="crm-label">{t('ABHA number (14 digits)')}
          <input className="crm-input" inputMode="numeric" value={num} maxLength={20} aria-invalid={!!live || err?.field === 'number'} aria-describedby="ab-num-err" onChange={(e) => setNum(e.target.value)} />
          {(live || err?.field === 'number') && <small id="ab-num-err" className="ab-err">{live ?? err?.message}</small>}
        </label>
        <label className="crm-label">{t('ABHA address')}
          <input className="crm-input" value={addr} maxLength={40} placeholder={"name@abdm"} aria-invalid={err?.field === 'address'} onChange={(e) => setAddr(e.target.value)} />
          {err?.field === 'address' && <small className="ab-err">{err.message}</small>}
        </label>
      </div>
      <label className="ab-consent"><input type="checkbox" checked={consent} onChange={(e) => setConsent(e.target.checked)} /> {t('The patient agreed to share their ABHA with the hospital')}</label>
      {err && !err.field && <small className="ab-err">{err.message}</small>}
      {err?.field === 'consent' && <small className="ab-err">{err.message}</small>}
      <small className="crm-sub">{t('Typed from the patient’s ABHA card. Shown to the desk and admins only.')}</small>
      <span className="ab-acts">
        <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setOpen(false)}>{t('Cancel')}</button>
        <button type="button" className="crm-btn is-sm" disabled={busy || !!live} onClick={() => void save()}>{t('Save')}</button>
      </span>
    </div>
  );
}
