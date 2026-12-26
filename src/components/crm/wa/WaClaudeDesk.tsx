'use client';

import { useCallback, useEffect, useMemo, useState } from 'react';
import { Bot, KeyRound, Play } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, Pill, Skeleton, type Tone } from '@/components/crm/ui';

import { t as tx, useLang } from '@/lib/i18n';
interface DeskDoc { id: string; when: string }
interface DeskRun { at: string; phone: string; name?: string | null; outcome: string; detail?: string | null; actions: string[] }
interface DeskRes {
  mode: 'off' | 'draft' | 'on'; model: string; rules: string; defaultRules: string;
  dailyCap: number; perChatCap: number; waitSeconds: number; staffQuietMinutes: number;
  docs: DeskDoc[]; documents: { id: string; name: string; mime: string }[];
  keySet: boolean; keyUnreadable: boolean; actAs?: string | null; changedAt?: string | null; canEdit: boolean;
  repliesToday: number; log: DeskRun[];
}
interface Form {
  mode: DeskRes['mode']; model: string; rules: string; dailyCap: number; perChatCap: number; waitSeconds: number; staffQuietMinutes: number;
  docs: DeskDoc[]; apiKey: string; clearKey: boolean;
}

const MODES: { key: DeskRes['mode']; label: string; hint: string }[] = [
  { key: 'off', label: 'Off', hint: 'Claude does nothing.' },
  { key: 'draft', label: 'Draft only', hint: 'Claude writes what it would send as a note on the lead. Nothing goes to the patient.' },
  { key: 'on', label: 'On', hint: 'Claude replies, books and alerts the doctor by itself.' },
];

const OUTCOME: Record<string, { label: string; tone: Tone }> = {
  replied: { label: 'Replied', tone: 'ok' }, drafted: { label: 'Drafted', tone: 'info' }, handed: { label: 'To the team', tone: 'warn' },
  no_reply: { label: 'No reply needed', tone: 'neutral' }, skipped: { label: 'Skipped', tone: 'neutral' }, error: { label: 'Error', tone: 'bad' },
};

function toForm(r: DeskRes): Form {
  return {
    mode: r.mode, model: r.model, rules: r.rules || r.defaultRules, dailyCap: r.dailyCap, perChatCap: r.perChatCap,
    waitSeconds: r.waitSeconds, staffQuietMinutes: r.staffQuietMinutes, docs: r.docs, apiKey: '', clearKey: false,
  };
}

/** Claude on the WhatsApp desk: answers chats by itself shortly after they come in. */
export function WaClaudeDesk({ toast }: { toast: (m: string) => void }) {
  useLang();
  const [data, setData] = useState<DeskRes | null>(null);
  const [form, setForm] = useState<Form | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const [tryPhone, setTryPhone] = useState('');
  const [trying, setTrying] = useState(false);
  const [tried, setTried] = useState<DeskRun | null>(null);

  const load = useCallback(async () => {
    try { const r = await crm.get<DeskRes>('/api/v1/whatsapp/claude-desk'); setData(r); setForm(toForm(r)); setError(null); }
    catch (e) { setError(friendlyError(e)); }
  }, []);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);
  const dirty = useMemo(() => !!data && !!form && (JSON.stringify(toForm(data)) !== JSON.stringify(form)), [data, form]);

  if (error && !data) return <ErrorBox message={error} onRetry={load} />;
  if (!data || !form) return <Skeleton h={260} />;
  const ro = !data.canEdit;
  const set = <K extends keyof Form>(k: K, v: Form[K]) => setForm((f) => (f ? { ...f, [k]: v } : f));
  const docOn = (id: string) => form.docs.find((d) => d.id === id);
  const setDoc = (id: string, when: string | null) =>
    set('docs', when === null ? form.docs.filter((d) => d.id !== id) : [...form.docs.filter((d) => d.id !== id), { id, when }]);

  const save = async () => {
    setSaving(true);
    try {
      await crm.put('/api/v1/whatsapp/claude-desk', { ...form, rules: form.rules.trim() === data.defaultRules.trim() ? '' : form.rules });
      await load();
      toast(form.mode === 'on' ? tx("Claude replies are on.") : form.mode === 'draft' ? tx("Claude writes drafts only.") : tx("Claude replies are off."));
    } catch (e) { toast(friendlyError(e)); } finally { setSaving(false); }
  };

  const tryIt = async () => {
    setTrying(true); setTried(null);
    try { setTried(await crm.post<DeskRun>('/api/v1/whatsapp/claude-desk/try', { phone: tryPhone })); }
    catch (e) { toast(friendlyError(e)); } finally { setTrying(false); }
  };

  return (
    <section className="crm-card wa-step">
      <div className="wa-step-head">
        <span className="wa-num" aria-hidden><Bot size={18} /></span>
        <div>
          <h2 className="crm-h2">{tx("Claude replies")}</h2>
          <p className="crm-sub">
            Claude answers chats by itself about {data.waitSeconds} seconds after someone writes, in their language, with the booking steps, the OPD fee and the address,
            and alerts the doctor. It keeps out of chats where staff wrote in the last {data.staffQuietMinutes} minutes, partners, the doctor&apos;s chat and the booking chat.
          </p>
        </div>
      </div>

      {ro && <div className="ld-banner"><span>{tx("Only an admin can change Claude replies.")}</span></div>}

      <div className="crm-chips" role="radiogroup" aria-label={tx("Claude replies")}>
        {MODES.map((m) => (
          <button key={m.key} type="button" className="crm-chip" role="radio" aria-checked={form.mode === m.key} aria-pressed={form.mode === m.key}
            disabled={ro} onClick={() => set('mode', m.key)} title={m.hint}>{tx(m.label)}</button>
        ))}
      </div>
      <p className="wa-hint">{MODES.find((m) => m.key === form.mode)?.hint} {data.mode !== 'off' && data.actAs ? tx("Bookings and doctor alerts go in {a}'s name.", { a: data.actAs }) : ''} Replies today: {data.repliesToday}.</p>

      <div className="wau-row">
        <label className="wa-field">
          <span className="wa-label"><KeyRound size={14} aria-hidden />{" "}{tx("Claude API key")}</span>
          <input type="password" className="crm-input" autoComplete="off" disabled={ro} value={form.apiKey} onChange={(e) => set('apiKey', e.target.value)}
            placeholder={data.keySet ? tx("Saved. Paste a new key to replace it.") : tx("Paste the key from console.anthropic.com")} />
          <span className="wa-hint">
            {data.keyUnreadable ? tx("The saved key can no longer be read: paste it again.") : data.keySet ? tx("A key is saved (it is encrypted and never shown).") : tx("No key saved yet.")}
            {data.keySet && !ro && <> <button type="button" className="wa-link" onClick={() => set('clearKey', !form.clearKey)}>{form.clearKey ? tx("Keep the key") : tx("Remove the key")}</button></>}
          </span>
        </label>
        <label className="wa-field">
          <span className="wa-label">{tx("Model")}</span>
          <input className="crm-input" disabled={ro} value={form.model} onChange={(e) => set('model', e.target.value)} />
          <span className="wa-hint">{tx("The Claude model that writes the replies.")}</span>
        </label>
      </div>

      <div className="wau-row">
        <label className="wa-field">
          <span className="wa-label">{tx("Most replies a day")}</span>
          <input type="number" className="crm-input" min={1} max={5000} disabled={ro} value={form.dailyCap} onChange={(e) => set('dailyCap', Number(e.target.value) || 1)} />
        </label>
        <label className="wa-field">
          <span className="wa-label">Most replies in one chat (24 hours)</span>
          <input type="number" className="crm-input" min={1} max={50} disabled={ro} value={form.perChatCap} onChange={(e) => set('perChatCap', Number(e.target.value) || 1)} />
          <span className="wa-hint">{tx("After that the chat is left to the team.")}</span>
        </label>
        <label className="wa-field">
          <span className="wa-label">Wait before answering (seconds)</span>
          <input type="number" className="crm-input" min={10} max={900} disabled={ro} value={form.waitSeconds} onChange={(e) => set('waitSeconds', Number(e.target.value) || 45)} />
        </label>
        <label className="wa-field">
          <span className="wa-label">Keep out after staff write (minutes)</span>
          <input type="number" className="crm-input" min={0} max={720} disabled={ro} value={form.staffQuietMinutes} onChange={(e) => set('staffQuietMinutes', Number(e.target.value) || 0)} />
        </label>
      </div>

      <label className="wa-field">
        <span className="wa-label">{tx("Rules Claude follows")}</span>
        <textarea className="crm-textarea" rows={14} disabled={ro} value={form.rules} maxLength={20000} onChange={(e) => set('rules', e.target.value)} />
        <span className="wa-hint">
          Facts Claude may use, what it must never say, the booking steps and when to alert the doctor. The doctor should agree to any medical wording here.
          {!ro && form.rules.trim() !== data.defaultRules.trim() && <> <button type="button" className="wa-link" onClick={() => set('rules', data.defaultRules)}>{tx("Go back to the standard rules")}</button></>}
        </span>
      </label>

      {data.documents.length > 0 && (
        <div className="wa-field">
          <span className="wa-label">{tx("Pictures and documents Claude may send")}</span>
          <span className="wa-hint">{tx("Tick a saved document and say when Claude should send it (for example: when someone asks what the doctor treats).")}</span>
          {data.documents.map((d) => {
            const on = docOn(d.id);
            return (
              <div key={d.id} className="wau-row">
                <label className="wau-switch"><input type="checkbox" disabled={ro} checked={!!on} onChange={(e) => setDoc(d.id, e.target.checked ? '' : null)} /> {d.name}</label>
                {on && <input className="crm-input" disabled={ro} value={on.when} maxLength={300} placeholder={tx("When to send it")} onChange={(e) => setDoc(d.id, e.target.value)} />}
              </div>
            );
          })}
        </div>
      )}

      {!ro && (
        <div className={`wa-savebar${dirty ? ' is-dirty' : ''}`}>
          <span>{dirty ? tx("You have unsaved changes.") : tx("All saved.")}</span>
          {dirty && <button type="button" className="crm-btn is-secondary" onClick={() => setForm(toForm(data))} disabled={saving}>{tx("Discard")}</button>}
          <button type="button" className="crm-btn" onClick={() => void save()} disabled={!dirty || saving}>{saving ? tx("Saving…") : tx("Save Claude replies")}</button>
        </div>
      )}

      {!ro && data.keySet && (
        <div className="wa-field">
          <span className="wa-label">{tx("Try it on a chat")}</span>
          <div className="wau-row">
            <input className="crm-input" value={tryPhone} onChange={(e) => setTryPhone(e.target.value)} placeholder={tx("Their WhatsApp number")} />
            <button type="button" className="crm-btn is-secondary" disabled={trying || tryPhone.trim().length < 10} onClick={() => void tryIt()}>
              <Play size={14} aria-hidden /> {trying ? tx("Asking Claude…") : 'What would Claude do?'}
            </button>
          </div>
          <span className="wa-hint">{tx("Nothing is sent, booked or alerted.")}</span>
          {tried && (
            <div className="wau-quote">
              <Pill tone={OUTCOME[tried.outcome]?.tone ?? 'neutral'}>{OUTCOME[tried.outcome]?.label ?? tried.outcome}</Pill>{' '}
              {tried.detail && <span style={{ whiteSpace: 'pre-wrap' }}>{tried.detail}</span>}
              {tried.actions.length > 0 && <div className="crm-sub">{tried.actions.join(' · ')}</div>}
            </div>
          )}
        </div>
      )}

      {data.log.length > 0 && (
        <div className="wa-field">
          <span className="wa-label">{tx("Latest")}</span>
          <ul className="wau-log">
            {data.log.slice(0, 20).map((r, i) => (
              <li key={i}>
                <span className="crm-sub">{new Date(r.at).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })}</span>{' '}
                <strong>{r.name || r.phone}</strong>{' '}
                <Pill tone={OUTCOME[r.outcome]?.tone ?? 'neutral'}>{OUTCOME[r.outcome]?.label ?? r.outcome}</Pill>{' '}
                {r.detail && <span>{r.detail.length > 160 ? r.detail.slice(0, 160) + '…' : r.detail}</span>}
                {r.actions.length > 0 && <span className="crm-sub"> · {r.actions.join(' · ')}</span>}
              </li>
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}
