'use client';

import { useCallback, useEffect, useMemo, useState } from 'react';
import Link from 'next/link';
import { Copy, Mail, MessageCircle, Printer, Share2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError, Modal, Pill, Skeleton } from '@/components/crm/ui';
import '@/components/crm/wa/wa-leads.css';

import { t as tx, useLang } from '@/lib/i18n';
interface LeadRow {
  id: string; name: string; phone: string; source: string; sourceLabel: string; sourceRef?: string | null; partnerName?: string | null;
  department?: string | null; status: string; lostReason?: string | null; ownerName?: string | null; note?: string | null;
  createdAt: string; firstResponseAt?: string | null; lastActivityAt: string;
}
interface Item { id: string; at: string; type: string; kind: string; msgType?: string | null; text: string; byName?: string | null; media?: { mime?: string | null; file?: string | null } | null }
interface LeadDetail { lead: LeadRow; timeline: Item[]; touches: { at: string; channel: string; kind: string; content?: string | null; broadcast?: string | null; ref?: string | null }[] }

export const LEAD_STATUS: Record<string, string> = { new: 'New lead', contacted: 'Contacted', appointment: 'Appointment', arrived: 'Came', admitted: 'Admitted', lost: 'Not interested' };
const TONE: Record<string, 'info' | 'warn' | 'ok' | 'bad' | 'accent'> = { new: 'info', contacted: 'warn', appointment: 'ok', arrived: 'ok', admitted: 'accent', lost: 'bad' };
const NEXT = 'Next step: ';
const WHY = 'Why: ';

const fmt = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit', timeZone: 'Asia/Kolkata' });
const at = (s: string) => fmt.format(new Date(s));
const mins = (m: number) => (m < 60 ? `${Math.max(1, Math.round(m))} min` : m < 60 * 24 ? tx("{a} h {b} min", { a: Math.floor(m / 60), b: Math.round(m % 60) }) : `${Math.round(m / 60 / 24)} days`);
const cut = (s: string, n = 140) => (s.length > n ? s.slice(0, n - 1) + '…' : s);

/** What happened with a lead, in order: where they came from, the first reply, each chat and call, what they said, and the outcome. */
export function LeadJourney({ leadId, onChanged, toast }: { leadId: string; onChanged?: () => void; toast: (m: string) => void }) {
  useLang();
  const [d, setD] = useState<LeadDetail | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [next, setNext] = useState('');
  const [outcome, setOutcome] = useState('');
  const [why, setWhy] = useState('');
  const [sharing, setSharing] = useState(false);

  const load = useCallback(async () => {
    try { const r = await crm.get<LeadDetail>(`/api/v1/leads/${leadId}`); setD(r); setErr(null); }
    catch (e) { setErr(friendlyError(e)); }
  }, [leadId]);
  useEffect(() => {
    const first = setTimeout(() => void load(), 0);
    const t = setInterval(() => { if (!document.hidden) void load(); }, 20000);
    return () => { clearTimeout(first); clearInterval(t); };
  }, [load]);

  const facts = useMemo(() => {
    if (!d) return null;
    const l = d.lead;
    const msgs = d.timeline.filter((x) => x.type === 'message');
    const theyWrote = msgs.filter((x) => x.kind === 'in').length;
    const weWrote = msgs.filter((x) => x.kind === 'out').length;
    const calls = d.timeline.filter((x) => x.type === 'activity' && x.kind === 'call').length;
    const notes = d.timeline.filter((x) => x.type === 'activity' && x.kind === 'note');
    const nextStep = [...notes].reverse().find((n) => n.text.startsWith(NEXT));
    const firstReply = l.firstResponseAt ? (new Date(l.firstResponseAt).getTime() - new Date(l.createdAt).getTime()) / 60000 : null;
    const steps: { at: string; what: string; said?: string; tone: string }[] = [];
    steps.push({ at: l.createdAt, what: tx("Came in · {a}", { a: l.sourceLabel }), said: [l.sourceRef, l.partnerName && `partner ${l.partnerName}`].filter(Boolean).join(' · ') || undefined, tone: 'start' });
    let lastDir = '';
    for (const x of d.timeline) {
      if (x.type === 'message') {
        if (x.kind === 'in' && lastDir !== 'in') steps.push({ at: x.at, what: 'They wrote', said: x.media ? tx("Sent {a}{b}", { a: x.msgType === 'image' ? tx("a photo") : tx("a file"), b: x.text && !/^(📷|📄)/u.test(x.text) ? ': ' + cut(x.text) : '' }) : cut(x.text), tone: 'them' });
        else if (x.kind === 'out' && lastDir !== 'out') steps.push({ at: x.at, what: tx("Reply{a}", { a: x.byName ? ' by ' + x.byName : '' }), said: cut(x.text), tone: 'us' });
        lastDir = x.kind;
      } else if (x.kind === 'call') { steps.push({ at: x.at, what: tx("Call{a}", { a: x.byName ? ' by ' + x.byName : '' }), said: cut(x.text), tone: 'us' }); lastDir = ''; }
      else if (x.kind === 'status' || x.kind === 'owner' || x.kind === 'reopened') { steps.push({ at: x.at, what: x.text, tone: 'status' }); lastDir = ''; }
      else if (x.kind === 'note') { steps.push({ at: x.at, what: x.text.startsWith(NEXT) ? tx("Next step set") : x.text.startsWith(WHY) ? tx("Outcome noted") : tx("Note{a}", { a: x.byName ? ' by ' + x.byName : '' }), said: cut(x.text.replace(NEXT, '').replace(WHY, '')), tone: 'note' }); lastDir = ''; }
    }
    return { theyWrote, weWrote, calls, nextStep, firstReply, steps };
  }, [d]);

  const act = async (fn: () => Promise<unknown>, ok: string) => {
    setBusy(true);
    try { await fn(); await load(); onChanged?.(); toast(ok); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const saveNext = () => act(async () => { await crm.post(`/api/v1/leads/${leadId}/notes`, { text: NEXT + next.trim() }); setNext(''); }, 'Next step saved.');
  const saveOutcome = () => act(async () => {
    const status = outcome || d!.lead.status;
    if (status !== d!.lead.status || (status === 'lost' && why.trim())) await crm.patch(`/api/v1/leads/${leadId}`, { status, lostReason: status === 'lost' ? why.trim() : undefined });
    if (why.trim()) await crm.post(`/api/v1/leads/${leadId}/notes`, { text: WHY + why.trim() });
    setWhy(''); setOutcome('');
  }, 'Outcome saved.');

  if (err && !d) return <aside className="lj"><p className="crm-error">{err}</p></aside>;
  if (!d || !facts) return <aside className="lj"><Skeleton h={360} /></aside>;
  const l = d.lead;

  return (
    <aside className="lj" aria-label={tx("Lead journey")}>
      <div className="lj-head">
        <h2 className="crm-h2" style={{ margin: 0 }}>{tx("Lead journey")}</h2>
        <Pill tone={TONE[l.status] ?? 'neutral'}>{tx(LEAD_STATUS[l.status] ?? l.status)}</Pill>
      </div>
      <div className="lj-facts">
        <div><span>{tx("First reply")}</span><strong>{facts.firstReply == null ? tx("Not yet") : mins(facts.firstReply)}</strong></div>
        <div><span>{tx("Contact")}</span><strong>{tx(facts.calls === 1 ? '{a} sent · {b} from them · {c} call' : '{a} sent · {b} from them · {c} calls', { a: facts.weWrote, b: facts.theyWrote, c: facts.calls })}</strong></div>
        <div><span>{tx("Handled by")}</span><strong>{l.ownerName ?? tx("Nobody yet")}</strong></div>
        <div><span>{tx("Next step")}</span><strong>{facts.nextStep ? cut(facts.nextStep.text.replace(NEXT, ''), 60) : tx("None set")}</strong></div>
      </div>
      <div className="lj-actions">
        <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setSharing(true)}><Share2 size={14} aria-hidden />{" "}{tx("Share lead")}</button>
        <Link className="crm-btn is-secondary is-sm" href={`/admin/leads?id=${l.id}`}>{tx("Open in Leads inbox")}</Link>
      </div>

      <ol className="lj-steps">
        {facts.steps.map((s, i) => (
          <li key={i} className={`is-${s.tone}`}>
            <span className="lj-at">{at(s.at)}</span>
            <strong>{s.what}</strong>
            {s.said && <span className="lj-said">{s.said}</span>}
          </li>
        ))}
      </ol>

      <div className="lj-form">
        <label className="crm-field">{tx("Next step")}
          <span style={{ display: 'flex', gap: 6 }}>
            <input className="crm-input" value={next} maxLength={200} onChange={(e) => setNext(e.target.value)} placeholder={tx("e.g. Call 13 Dec, 8 am to confirm camp")} />
            <button type="button" className="crm-btn is-secondary" disabled={busy || !next.trim()} onClick={() => void saveNext()}>{tx("Save")}</button>
          </span>
        </label>
        <label className="crm-field">{tx("Outcome")}
          <select className="crm-select" value={outcome || l.status} onChange={(e) => setOutcome(e.target.value)}>
            <option value="new">{tx("New lead")}</option>
            <option value="contacted">{tx("Still talking")}</option>
            <option value="appointment">{tx("Appointment booked")}</option>
            <option value="arrived">{tx("Came to OPD / camp")}</option>
            <option value="admitted">{tx("Admitted")}</option>
            <option value="lost">{tx("Not interested")}</option>
          </select>
        </label>
        <label className="crm-field">Why (what they said)
          <input className="crm-input" value={why} maxLength={300} onChange={(e) => setWhy(e.target.value)} placeholder={tx("e.g. too far, fee, went elsewhere, booked camp")} />
        </label>
        <button type="button" className="crm-btn" disabled={busy || ((outcome || l.status) === l.status && !why.trim())} onClick={() => void saveOutcome()}>{tx("Save outcome")}</button>
        {l.status === 'lost' && l.lostReason && <p className="crm-sub" style={{ margin: 0 }}>Lost because: {l.lostReason}</p>}
      </div>
      {sharing && <ShareLead d={d} steps={facts.steps} onClose={() => setSharing(false)} toast={toast} onShared={() => void load()} />}
    </aside>
  );
}

/** One short summary of a lead to pass to a colleague or doctor: WhatsApp, copy, print to PDF or email. Each share is logged on the lead. */
function ShareLead({ d, steps, onClose, toast, onShared }: {
  d: LeadDetail; steps: { at: string; what: string; said?: string }[]; onClose: () => void; toast: (m: string) => void; onShared: () => void;
}) {
  useLang();
  const [inc, setInc] = useState({ journey: true, files: true, phone: false });
  const l = d.lead;
  const files = d.timeline.filter((x) => x.media).map((x) => x.media?.file || (x.msgType === 'image' ? 'photo' : 'file'));
  const text = useMemo(() => {
    const lines = [
      `*Lead: ${l.name}*`,
      inc.phone ? tx("Phone: +{a}", { a: l.phone }) : null,
      `Came from: ${tx(l.sourceLabel)}${l.sourceRef ? ` (${l.sourceRef})` : ''} · ${at(l.createdAt)}`,
      l.department ? tx("Department: {a}", { a: l.department }) : null,
      l.note ? tx("Asked: {a}", { a: cut(l.note, 200) }) : null,
      `Status: ${tx(LEAD_STATUS[l.status] ?? l.status)}${l.status === 'lost' && l.lostReason ? ` (${l.lostReason})` : ''}`,
      `Handled by: ${l.ownerName ?? tx("Nobody yet")}`,
      inc.journey && steps.length > 1 ? '\n*Journey*\n' + steps.slice(-8).map((s) => `• ${at(s.at)}: ${s.what}${s.said ? ` – ${cut(s.said, 90)}` : ''}`).join('\n') : null,
      inc.files && files.length ? `\nFiles in the chat: ${files.slice(0, 8).join(', ')}` : null,
      '\n— NexMarket',
    ];
    return lines.filter(Boolean).join('\n');
  }, [l, inc, steps, files]);

  const log = (how: string) => { void crm.post(`/api/v1/leads/${l.id}/notes`, { text: `Lead summary shared by ${how}${inc.phone ? ' (with phone number)' : ''}` }).then(onShared).catch(() => undefined); };
  const viaWhatsApp = () => { window.open(`https://wa.me/?text=${encodeURIComponent(text)}`, '_blank', 'noopener'); log('WhatsApp'); };
  const copy = async () => { try { await navigator.clipboard.writeText(text); toast(tx("Copied.")); log('copy'); } catch { toast(tx("Couldn’t copy. Select the text and copy it.")); } };
  const email = () => { window.location.href = `mailto:?subject=${encodeURIComponent(`Lead: ${l.name}`)}&body=${encodeURIComponent(text.replace(/\*/g, ''))}`; log('email'); };
  const print = () => {
    const w = window.open('', '_blank', 'noopener,width=720,height=900');
    if (!w) { toast(tx("Allow pop-ups to print.")); return; }
    const esc = (s: string) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;');
    w.document.write(`<!doctype html><title>Lead: ${esc(l.name)}</title><pre style="font:15px/1.6 system-ui,sans-serif;white-space:pre-wrap;padding:24px">${esc(text.replace(/\*/g, ''))}</pre>`);
    w.document.close(); w.focus(); w.print();
    log('PDF / print');
  };

  return (
    <Modal title={tx("Share {a}", { a: l.name })} onClose={onClose} wide>
      <pre className="lj-share-text">{text}</pre>
      <fieldset className="lj-inc">
        <legend>{tx("Include")}</legend>
        <label><input type="checkbox" checked={inc.journey} onChange={(e) => setInc({ ...inc, journey: e.target.checked })} /> Journey (contacts and what they said)</label>
        <label><input type="checkbox" checked={inc.files} onChange={(e) => setInc({ ...inc, files: e.target.checked })} />{" "}{tx("Names of files in the chat")}</label>
        <label><input type="checkbox" checked={inc.phone} onChange={(e) => setInc({ ...inc, phone: e.target.checked })} />{" "}{tx("Phone number")}</label>
      </fieldset>
      <div className="lj-share-btns">
        <button type="button" className="crm-btn wa-green" onClick={viaWhatsApp}><MessageCircle size={15} aria-hidden />{" "}{tx("WhatsApp a colleague")}</button>
        <button type="button" className="crm-btn is-secondary" onClick={() => void copy()}><Copy size={15} aria-hidden />{" "}{tx("Copy text")}</button>
        <button type="button" className="crm-btn is-secondary" onClick={print}><Printer size={15} aria-hidden />{" "}{tx("PDF / print")}</button>
        <button type="button" className="crm-btn is-secondary" onClick={email}><Mail size={15} aria-hidden />{" "}{tx("Email")}</button>
      </div>
      <p className="crm-sub" style={{ margin: 0 }}>{tx("For hospital staff and doctors only. The phone number stays out unless ticked, and each share is noted on the lead.")}</p>
    </Modal>
  );
}
