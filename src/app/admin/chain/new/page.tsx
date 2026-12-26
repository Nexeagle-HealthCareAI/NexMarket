'use client';

import { useEffect, useMemo, useState } from 'react';
import Link from 'next/link';
import { ArrowLeft, Check } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { loadChain, switchCentre, useChain } from '@/lib/crm/chain';
import { useAgentStore } from '@/store/agent-store';
import { orgName, practice } from '@/lib/crm/access';
import { Empty, friendlyError, PageHead, Skeleton, useLoader } from '@/components/crm/ui';

interface Person { agentId: string; name: string; role: string; kind?: string; isActive: boolean }
interface Check { key: string | null; available: boolean; message: string }

const ROLE: Record<string, string> = { Admin: 'Admin', MarketingManager: 'Marketing manager', HospitalRep: 'Desk', DigitalMarketing: 'Digital marketing' };
const slug = (s: string) => s.toLowerCase().normalize('NFKD').replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 30);

/** Adds a centre to the chain: its own data and sign-in name, settings copied from a centre you run, and the staff who work there. */
export default function NewCentrePage() {
  const chain = useChain();
  const me = useAgentStore((s) => s.agentId);
  const people = useLoader(() => crm.get<Person[]>('/api/v1/access/people'));

  const [name, setName] = useState('');
  const [kind, setKind] = useState('clinic');
  const [town, setTown] = useState('');
  const [address, setAddress] = useState('');
  const [key, setKey] = useState('');
  const [keyTouched, setKeyTouched] = useState(false);
  const [copyFrom, setCopyFrom] = useState('');
  const [copy, setCopy] = useState<string[] | null>(null);
  const [whatsapp, setWhatsapp] = useState<'shared' | 'own'>('shared');
  const [staff, setStaff] = useState<string[]>([]);
  const [checked, setCheck] = useState<(Check & { for: string }) | null>(null);
  const [fields, setFields] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const [made, setMade] = useState<{ key: string; name: string } | null>(null);

  const signInName = keyTouched ? key : slug(name);
  const parts = chain?.copyParts ?? [];
  const ticked = copy ?? parts.map((p) => p.key);
  const listed = (chain?.centres ?? []).filter((c) => c.status === 'active');
  // Before the chain exists, the only centre to copy from is the one you are in.
  const sources = listed.length ? listed : chain ? [{ key: chain.current, name: practice().hospital || orgName('full'), current: true }] : [];
  const from = copyFrom || sources.find((c) => c.current)?.key || '';

  useEffect(() => {
    if (signInName.length < 3) return;
    const t = window.setTimeout(() => {
      crm.get<Check>(`/api/v1/chain/centres/check?key=${encodeURIComponent(signInName)}`)
        .then((c) => setCheck({ ...c, for: signInName })).catch(() => setCheck(null));
    }, 400);
    return () => window.clearTimeout(t);
  }, [signInName]);

  const check = checked && checked.for === signInName ? checked : null;
  const team = useMemo(() => (people.data ?? []).filter((p) => p.isActive && p.agentId !== me && p.kind !== 'field'), [people.data, me]);

  if (!chain) return <main className="crm-page"><Skeleton h={480} /></main>;
  if (!chain.canAddCentre) return <main className="crm-page"><PageHead title="New centre" /><Empty title="For chain admins">Ask a chain admin to add the centre.</Empty></main>;

  const valid = name.trim().length >= 3 && town.trim().length >= 2 && signInName.length >= 3 && check?.available !== false;

  const save = async () => {
    setBusy(true); setErr(null); setFields({});
    try {
      const r = await crm.post<{ key: string }>('/api/v1/chain/centres', {
        name: name.trim(), kind, town: town.trim(), address: address.trim(), key: signInName,
        copyFrom: ticked.length ? from : '', copy: ticked, whatsApp: whatsapp, staff,
      });
      await loadChain(true);
      setMade({ key: r.key, name: name.trim() });
    } catch (e) {
      const body = (e instanceof Error ? e.message : '').match(/→ \d{3}: ([\s\S]+)$/)?.[1];
      try { const f = body ? (JSON.parse(body) as { fields?: Record<string, string> }).fields : undefined; if (f) setFields(f); } catch { /* not JSON */ }
      setErr(friendlyError(e));
    } finally { setBusy(false); }
  };

  if (made) {
    return (
      <main className="crm-page">
        <section className="crm-card nc-done">
          <span className="nc-done-mark" aria-hidden><Check size={22} /></span>
          <h1 className="crm-h1" style={{ margin: 0 }}>{made.name} is ready</h1>
          <p className="crm-sub">Staff sign in with the name <strong>{made.key}</strong> and their usual password. {whatsapp === 'shared'
            ? 'WhatsApp chats stay in the head office inbox; send patients here with "Send to another centre" on a lead.'
            : 'Connect its own WhatsApp number in Settings once you are inside it.'}</p>
          <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
            <button type="button" className="crm-btn" onClick={() => void switchCentre(made.key, whatsapp === 'own' ? '/admin/settings' : '/admin/today')}>Open {made.name}</button>
            <Link href="/admin/chain" className="crm-btn is-secondary">All centres</Link>
          </div>
        </section>
      </main>
    );
  }

  const toggle = (list: string[], v: string) => (list.includes(v) ? list.filter((x) => x !== v) : [...list, v]);

  return (
    <main className="crm-page">
      <Link href="/admin/chain" className="nt-link" style={{ display: 'inline-flex', alignItems: 'center', gap: 4 }}><ArrowLeft size={15} aria-hidden /> All centres</Link>
      <PageHead title="New centre" sub="A clinic, lab, diagnostic centre or hospital of the chain. It gets its own data; you move in and out of it from the top bar." />
      <div className="nc-grid">
        <section className="crm-card nc-step" aria-labelledby="nc-1">
          <h2 className="crm-h2" id="nc-1"><span className="nc-num">1</span> The centre</h2>
          <label className="crm-field">Name
            <input className="crm-input" value={name} maxLength={120} onChange={(e) => setName(e.target.value)} placeholder="e.g. Glisan Clinic Araria" />
            {fields.name && <span className="crm-error">{fields.name}</span>}
          </label>
          <div className="nc-row">
            <label className="crm-field">What it is
              <select className="crm-select" value={kind} onChange={(e) => setKind(e.target.value)}>
                {chain.kinds.map((k) => <option key={k.key} value={k.key}>{k.label}</option>)}
              </select>
            </label>
            <label className="crm-field">Town
              <input className="crm-input" value={town} maxLength={60} onChange={(e) => setTown(e.target.value)} placeholder="e.g. Araria" />
              {fields.town && <span className="crm-error">{fields.town}</span>}
            </label>
          </div>
          <label className="crm-field">Address (for patients and maps)
            <input className="crm-input" value={address} maxLength={300} onChange={(e) => setAddress(e.target.value)} placeholder="Street, landmark, town, PIN" />
          </label>
          <label className="crm-field">Sign-in name
            <input className="crm-input" value={signInName} maxLength={30} onChange={(e) => { setKeyTouched(true); setKey(slug(e.target.value)); }} />
            <span className={check && !check.available ? 'crm-error' : 'crm-sub'}>{fields.key ?? check?.message ?? 'Staff type it on the sign-in page. 3 to 30 letters, numbers and dashes.'}</span>
          </label>
        </section>

        <section className="crm-card nc-step" aria-labelledby="nc-2">
          <h2 className="crm-h2" id="nc-2"><span className="nc-num">2</span> Copy settings</h2>
          <label className="crm-field">Copy from
            <select className="crm-select" value={from} onChange={(e) => setCopyFrom(e.target.value)}>
              {sources.map((c) => <option key={c.key} value={c.key}>{c.name}{c.current ? ' (this centre)' : ''}</option>)}
            </select>
          </label>
          <fieldset className="nc-checks">
            <legend className="sr-only">What to copy</legend>
            {parts.map((p) => (
              <label key={p.key}><input type="checkbox" checked={ticked.includes(p.key)} onChange={() => setCopy(toggle(ticked, p.key))} /> {p.label}</label>
            ))}
          </fieldset>
          <p className="crm-sub" style={{ margin: 0 }}>Patients, chats and leads are never copied. Names in copied messages and rules change to the new centre&apos;s; the Claude desk starts switched off until you turn it on there.</p>
        </section>

        <section className="crm-card nc-step" aria-labelledby="nc-3">
          <h2 className="crm-h2" id="nc-3"><span className="nc-num">3</span> WhatsApp</h2>
          <div className="nc-choice" role="radiogroup" aria-label="WhatsApp number">
            <label className={whatsapp === 'shared' ? 'is-on' : ''}>
              <input type="radio" name="wa" checked={whatsapp === 'shared'} onChange={() => setWhatsapp('shared')} />
              <strong>Same number as the chain</strong>
              <span>Chats stay in the head office inbox. The desk sends patients to this centre from a lead.</span>
            </label>
            <label className={whatsapp === 'own' ? 'is-on' : ''}>
              <input type="radio" name="wa" checked={whatsapp === 'own'} onChange={() => setWhatsapp('own')} />
              <strong>Its own number</strong>
              <span>Connect it in this centre&apos;s Settings after it is made. Templates are copied if ticked above.</span>
            </label>
          </div>
        </section>

        <section className="crm-card nc-step" aria-labelledby="nc-4">
          <h2 className="crm-h2" id="nc-4"><span className="nc-num">4</span> Who works there</h2>
          <p className="crm-sub" style={{ margin: 0 }}>You are added as admin. Tick the people who also work in the new centre; they keep their role and password. You can change this later on All centres.</p>
          {people.error ? <p className="crm-error">{people.error}</p> : !people.data ? <Skeleton h={120} /> : team.length === 0 ? <p className="crm-sub">No one else on the team yet.</p> : (
            <ul className="nc-staff">
              {team.map((p) => (
                <li key={p.agentId}>
                  <label><input type="checkbox" checked={staff.includes(p.agentId)} onChange={() => setStaff(toggle(staff, p.agentId))} />
                    <span>{p.name}</span><small>{ROLE[p.role] ?? p.role}</small></label>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>

      <div className="nc-foot">
        {err && <p className="crm-error" role="alert" style={{ margin: 0 }}>{err}</p>}
        <span className="crm-sub">Setting up takes about a minute.</span>
        <Link href="/admin/chain" className="crm-btn is-secondary">Cancel</Link>
        <button type="button" className="crm-btn" disabled={!valid || busy} onClick={() => void save()}>{busy ? 'Setting up…' : 'Add centre'}</button>
      </div>
    </main>
  );
}
