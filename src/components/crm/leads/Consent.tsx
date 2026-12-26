'use client';

import { useCallback, useEffect, useState } from 'react';
import { Download, ShieldCheck, Trash2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError, Modal } from '@/components/crm/ui';

import { t as tx, useLang } from '@/lib/i18n';
interface ConsentNow { kind: string; label: string; what: string; given?: boolean | null; source?: string | null; sourceLabel?: string | null; at?: string | null; note?: string | null }
interface ConsentHist { kind: string; kindLabel: string; given: boolean; sourceLabel: string; note?: string | null; at: string; by?: string | null }
interface ConsentRes { now: ConsentNow[]; history: ConsentHist[]; optOut: boolean }

const when = (iso: string) => new Date(iso).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' });
const HOW = [{ k: 'call', l: 'On a call' }, { k: 'desk', l: 'At the desk' }, { k: 'form', l: 'On a form' }];

/**
 * "Consent" in a lead's panel: their current yes or no to WhatsApp messages, marketing and sharing with other centres,
 * how and when each was given, a copy of their data, and (admins) erasing it on request.
 */
export function ConsentCard({ leadId, phone, editable, isAdmin, onChanged, toast }: {
  leadId: string; phone: string; editable: boolean; isAdmin: boolean; onChanged: () => void; toast: (m: string) => void;
}) {
  useLang();
  const [d, setD] = useState<ConsentRes | null>(null);
  const [how, setHow] = useState('call');
  const [busy, setBusy] = useState(false);
  const [showAll, setShowAll] = useState(false);
  const [erasing, setErasing] = useState(false);
  const [confirm, setConfirm] = useState('');

  const load = useCallback(async () => {
    try { setD(await crm.get<ConsentRes>(`/api/v1/leads/${leadId}/consent`)); } catch { /* the card stays empty */ }
  }, [leadId]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const record = async (kind: string, given: boolean) => {
    setBusy(true);
    try {
      setD(await crm.post<ConsentRes>(`/api/v1/leads/${leadId}/consent`, { kind, given, source: how }));
      toast(given ? tx("Yes recorded.") : kind === 'whatsapp' ? tx("No recorded. They won’t get any WhatsApp messages now.") : tx("No recorded."));
      onChanged();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const exportData = async () => {
    try { await crm.download(`/api/v1/leads/${leadId}/export`, `data-${phone}.json`); toast(tx("Their data was downloaded. Share it only with them.")); }
    catch (e) { toast(friendlyError(e)); }
  };
  const erase = async () => {
    setBusy(true);
    try { await crm.post(`/api/v1/leads/${leadId}/erase`, { confirm }); toast(tx("Their data was erased. The number stays only on the do-not-message list.")); setErasing(false); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  if (!d) return null;
  return (
    <div className="ld-fact cn-fact">
      <span className="cn-head"><ShieldCheck size={15} aria-hidden="true" />{" "}{tx("Consent")}</span>
      <ul className="cn-list">
        {d.now.map((c) => (
          <li key={c.kind}>
            <div className="cn-what"><strong>{tx(c.label)}</strong><span>{c.what}</span></div>
            <span className={c.given === true ? 'cn-pill is-yes' : c.given === false ? 'cn-pill is-no' : 'cn-pill'}>
              {c.given === true ? tx("Yes") : c.given === false ? tx("No") : tx("Not asked")}
            </span>
            <span className="cn-how">{c.at ? `${tx(c.sourceLabel ?? "")}, ${when(c.at)}` : ''}</span>
            {editable && (
              <span className="cn-acts">
                {c.given !== true && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void record(c.kind, true)}>{tx("Record yes")}</button>}
                {c.given !== false && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void record(c.kind, false)}>{tx("Record no")}</button>}
              </span>
            )}
          </li>
        ))}
      </ul>
      {editable && (
        <label className="cn-src">{tx("How they said it")}
          <select className="crm-select" value={how} onChange={(e) => setHow(e.target.value)}>
            {HOW.map((h) => <option key={h.k} value={h.k}>{tx(h.l)}</option>)}
          </select>
        </label>
      )}
      {d.history.length > 0 && (
        <button type="button" className="wa-link cn-toggle" onClick={() => setShowAll((v) => !v)}>{showAll ? tx("Hide the record") : tx("Full record ({a})", { a: d.history.length })}</button>
      )}
      {showAll && (
        <ul className="cn-hist">
          {d.history.map((h, i) => <li key={i}>{when(h.at)}: {h.given ? 'yes' : 'no'} to {h.kindLabel.toLowerCase()}, {h.sourceLabel.toLowerCase()}{h.by ? ` (${h.by})` : ''}</li>)}
        </ul>
      )}
      <span className="cn-acts">
        <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void exportData()}><Download size={14} aria-hidden="true" />{" "}{tx("Copy of their data")}</button>
        {isAdmin && <button type="button" className="crm-btn is-secondary is-sm cn-erase" onClick={() => { setConfirm(''); setErasing(true); }}><Trash2 size={14} aria-hidden="true" />{" "}{tx("Erase on request")}</button>}
      </span>

      {erasing && (
        <Modal title="Erase this person's data?" onClose={() => setErasing(false)}
          actions={<>
            <button type="button" className="crm-btn is-secondary" onClick={() => setErasing(false)}>{tx("Cancel")}</button>
            <button type="button" className="crm-btn is-danger" disabled={busy || confirm !== 'ERASE'} onClick={() => void erase()}>{tx("Erase for ever")}</button>
          </>}>
          <p>{tx("Their name, notes, message texts and files, report readings and activity are removed. This can't be undone.")}</p>
          <p>{tx("The number stays only on the do-not-message list, so nobody messages them again.")}</p>
          <label className="cn-src">{tx("Type ERASE to confirm")}
            <input className="crm-input" value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="off" />
          </label>
        </Modal>
      )}
    </div>
  );
}
