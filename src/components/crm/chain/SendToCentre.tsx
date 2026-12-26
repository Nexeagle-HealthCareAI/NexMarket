'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { kindLabel, useChain } from '@/lib/crm/chain';
import { friendlyError, Modal } from '@/components/crm/ui';

/**
 * Sends a lead to another centre of the chain (clinic to hospital, hospital to lab). The other centre gets a new lead
 * with the name, phone and note, and, when ticked, what was read from their reports and the chat so far.
 */
export function SendToCentre({ leadId, name, onClose, onSent }: { leadId: string; name: string; onClose: () => void; onSent: (to: string) => void }) {
  const chain = useChain();
  const others = (chain?.centres ?? []).filter((c) => !c.current && c.status === 'active');
  const [to, setTo] = useState(others[0]?.key ?? '');
  const [note, setNote] = useState('');
  const [withReports, setWithReports] = useState(true);
  const [withChat, setWithChat] = useState(false);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const target = others.find((c) => c.key === to);

  const send = async () => {
    setBusy(true); setErr(null);
    try {
      await crm.post(`/api/v1/chain/leads/${leadId}/send`, { to, note: note.trim(), withReports, withChat });
      onSent(target?.name ?? to);
    } catch (e) { setErr(friendlyError(e)); setBusy(false); }
  };

  return (
    <Modal title={`Send ${name} to another centre`} onClose={onClose}
      actions={<>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button>
        <button type="button" className="crm-btn" disabled={busy || !to} onClick={() => void send()}>{busy ? 'Sending…' : `Send to ${target?.name ?? 'the centre'}`}</button>
      </>}>
      {others.length === 0 ? <p className="crm-sub">There is no other centre in your chain yet.</p> : (
        <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
          <label className="crm-field">Send to
            <select className="crm-select" value={to} onChange={(e) => setTo(e.target.value)}>
              {others.map((c) => <option key={c.key} value={c.key}>{c.name} ({[kindLabel(c.kinds), c.town].filter(Boolean).join(', ')})</option>)}
            </select>
          </label>
          <label className="crm-field">Why, for the other centre&apos;s desk
            <textarea className="crm-input" rows={3} maxLength={1000} value={note} onChange={(e) => setNote(e.target.value)}
              placeholder="e.g. Seen in OPD here; the doctor wants him seen at the hospital this week." />
          </label>
          <fieldset className="sc-with">
            <legend>What goes with them</legend>
            <label><input type="checkbox" checked disabled /> Name, phone and the note above</label>
            <label><input type="checkbox" checked={withReports} onChange={(e) => setWithReports(e.target.checked)} /> What was read from their reports</label>
            <label><input type="checkbox" checked={withChat} onChange={(e) => setWithChat(e.target.checked)} /> The WhatsApp chat so far</label>
          </fieldset>
          <p className="crm-sub" style={{ margin: 0 }}>The other centre gets it in its Leads inbox (added to their lead if they already know this number). This lead stays here and shows where it went.</p>
          {err && <p className="crm-error" role="alert">{err}</p>}
        </div>
      )}
    </Modal>
  );
}
