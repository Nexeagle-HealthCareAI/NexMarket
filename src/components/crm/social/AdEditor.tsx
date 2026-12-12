'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { AlertTriangle, ArrowLeft, Check, ImagePlus, Send, Trash2, X as XIcon } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Skeleton, friendlyError } from '@/components/crm/ui';
import { place } from '@/lib/crm/access';
import { moneyFmt } from './shared';

interface Place { name: string; lat: number; lng: number; km: number }
interface AdCheck { problems: string[]; warnings: string[]; passed: string[]; maxSpend?: number | null; days?: number | null }
export interface Ad {
  id: string; name: string; goal: 'whatsapp' | 'form' | 'calls' | 'web'; places: Place[]; ageMin: number; ageMax: number; languages: string[];
  text: string; headline?: string | null; formId?: string | null; formName?: string | null; pagePath?: string | null; phone?: string | null;
  dailyBudget: number; startOn?: string | null; endOn?: string | null; status: 'draft' | 'publishing' | 'published' | 'failed'; error?: string | null;
  picture?: { url: string; name?: string | null; type?: string | null } | null; campaignId?: string | null; check?: AdCheck | null;
}
interface Meta {
  ready: boolean; problem?: string | null; adAccount?: string | null; currency: string; page?: string | null; instagram?: string | null;
  places: { name: string; lat: number; lng: number }[]; forms: { id: string; name?: string | null }[];
  posts: { id: string; body: string; picture?: string | null; status: string }[]; siteUrl?: string | null; phone?: string | null;
}

const GOAL_LIST: { k: Ad['goal']; title: string; text: string; button: string }[] = [
  { k: 'whatsapp', title: 'WhatsApp chats', text: 'People tap and message the hospital on WhatsApp. Chats land in the Leads inbox as "Ad".', button: 'Send WhatsApp message' },
  { k: 'form', title: 'Lead form', text: 'A short form inside Facebook. Entries come into Lead forms and the Leads inbox.', button: 'Sign up' },
  { k: 'calls', title: 'Phone calls', text: 'A Call now button. Shown on phones only.', button: 'Call now' },
  { k: 'web', title: 'Website visits', text: 'Opens a page on the website, with the tracked code.', button: 'Learn more' },
];
const LANGS = [{ k: 'hi', l: 'Hindi' }, { k: 'en', l: 'English' }, { k: 'bn', l: 'Bengali' }, { k: 'ur', l: 'Urdu' }];
const KMS = [5, 10, 15, 20, 25, 30, 40, 50, 60, 80];
const AGES = [18, 21, 25, 30, 35, 40, 45, 50, 55, 60, 65];
const dayLong = new Intl.DateTimeFormat('en-IN', { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' });
const dl = (d?: string | null) => (d ? dayLong.format(new Date(d + 'T00:00:00Z')) : '');

function useMeta() {
  const [meta, setMeta] = useState<Meta | null>(null);
  useEffect(() => {
    let cancelled = false;
    crm.get<Meta>('/api/v1/social/meta-ads/meta').then((m) => { if (!cancelled) setMeta(m); }).catch(() => { /* the editor still works without it */ });
    return () => { cancelled = true; };
  }, []);
  return meta;
}

/** Social → Ads → New ad: goal, who sees it, the ad, budget and dates. Saves as you go; nothing goes to Meta from here. */
export function AdEditor({ id, canEdit, toast, onBack, onCheck, onOpen }: {
  id: string; canEdit: boolean; toast: (m: string) => void; onBack: () => void; onCheck: (id: string) => void; onOpen: (id: string) => void;
}) {
  const meta = useMeta();
  const [ad, setAd] = useState<Ad | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [dirty, setDirty] = useState(false);
  const [saving, setSaving] = useState(false);
  const [busy, setBusy] = useState(false);
  const [view, setView] = useState<'fb' | 'ig'>('fb');
  const fileRef = useRef<HTMLInputElement>(null);
  const edits = useRef(0);
  const latest = useRef<Ad | null>(null);

  const load = useCallback(async () => {
    try { const a = await crm.get<Ad>(`/api/v1/social/meta-ads/ads/${id}`); setAd(a); latest.current = a; setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [id]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const locked = !canEdit || ad?.status === 'published' || ad?.status === 'publishing';
  const set = (ch: Partial<Ad>) => {
    if (locked) return;
    edits.current += 1;
    setAd((a) => { const n = a ? { ...a, ...ch } : a; latest.current = n; return n; });
    setDirty(true);
  };

  const save = useCallback(async (): Promise<Ad | null> => {
    const a = latest.current;
    if (!a) return null;
    const at = edits.current;
    setSaving(true);
    try {
      const r = await crm.put<Ad>(`/api/v1/social/meta-ads/ads/${a.id}`, {
        name: a.name, goal: a.goal, places: a.places, ageMin: a.ageMin, ageMax: a.ageMax, languages: a.languages, text: a.text, headline: a.headline ?? '',
        formId: a.formId ?? '', formName: a.formName ?? '', pagePath: a.pagePath ?? '', phone: a.phone ?? '', dailyBudget: a.dailyBudget,
        startOn: a.startOn || null, endOn: a.endOn || null, noEnd: !a.endOn,
      });
      // Only the check and the picture come back from the server; what is typed stays as typed.
      setAd((cur) => (cur ? { ...cur, check: r.check, status: r.status, error: r.error } : r));
      if (at === edits.current) setDirty(false);
      return r;
    } catch (e) { toast(friendlyError(e)); return null; } finally { setSaving(false); }
  }, [toast]);

  useEffect(() => {
    if (!dirty) return;
    const t = setTimeout(() => void save(), 800);
    return () => clearTimeout(t);
  }, [dirty, ad, save]);

  const upload = async (file: File) => {
    if (!ad) return;
    setBusy(true);
    try {
      const form = new FormData(); form.append('file', file, file.name);
      const r = await crm.upload<Ad>(`/api/v1/social/meta-ads/ads/${ad.id}/picture`, form);
      setAd((cur) => (cur ? { ...cur, picture: r.picture, check: r.check } : r));
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); if (fileRef.current) fileRef.current.value = ''; }
  };
  const fromPost = async (postId: string) => {
    if (!postId) return;
    setBusy(true);
    try {
      const r = await crm.post<Ad>(`/api/v1/social/meta-ads/ads/from-post/${postId}`, {});
      if (ad && !ad.text && !ad.picture) await crm.del(`/api/v1/social/meta-ads/ads/${ad.id}`).catch(() => undefined);
      toast('Made from the post. The text and picture are filled in.');
      onOpen(r.id);
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const remove = async () => {
    if (!ad || !window.confirm('Delete this draft? Nothing was sent to Meta.')) return;
    try { await crm.del(`/api/v1/social/meta-ads/ads/${ad.id}`); onBack(); } catch (e) { toast(friendlyError(e)); }
  };
  const next = async () => { if (dirty) await save(); onCheck(id); };
  const close = async () => { if (dirty) await save(); onBack(); };

  if (error && !ad) return <ErrorBox message={error} onRetry={load} />;
  if (!ad) return <Skeleton h={600} />;
  const money = moneyFmt(meta?.currency ?? 'INR', 0);
  const goal = GOAL_LIST.find((g) => g.k === ad.goal)!;
  const free = (meta?.places ?? []).filter((p) => !ad.places.some((x) => x.name === p.name));
  const days = ad.startOn && ad.endOn ? Math.round((Date.parse(ad.endOn) - Date.parse(ad.startOn)) / 864e5) + 1 : null;
  const check = ad.check;

  return (
    <div className="mad-page">
      <div className="mad-head">
        <button type="button" className="wa-link" onClick={() => void close()}><ArrowLeft size={15} aria-hidden /> Ads</button>
        <input className="mad-title" value={ad.name} onChange={(e) => set({ name: e.target.value })} aria-label="Ad name" disabled={locked} maxLength={120} />
        <span className="crm-sub" aria-live="polite">{saving ? 'Saving…' : dirty ? '' : ad.status === 'published' ? 'On Meta' : 'Draft saved · nothing goes to Meta until you check and publish'}</span>
      </div>
      {meta && !meta.ready && <div className="ld-banner"><span><strong>Can&apos;t publish yet.</strong> {meta.problem}</span></div>}
      {ad.status === 'failed' && ad.error && <div className="ld-banner"><span><strong>Last try failed.</strong> {ad.error}</span></div>}

      <div className="mad-split">
        <div className="mad-main">
          <section className="crm-card mad-sec">
            <h2 className="crm-h2">1 · What should people do?</h2>
            <div className="mad-goals" role="radiogroup" aria-label="Goal">
              {GOAL_LIST.map((g) => (
                <button key={g.k} type="button" role="radio" aria-checked={ad.goal === g.k} className="mad-goal-card" disabled={locked} onClick={() => set({ goal: g.k })}>
                  <strong>{g.title}</strong><span>{g.text}</span>
                </button>
              ))}
            </div>
            {ad.goal === 'form' && (
              <label className="wa-field">
                <span className="wa-label">Lead form</span>
                <select className="crm-select" value={ad.formId ?? ''} disabled={locked} onChange={(e) => set({ formId: e.target.value, formName: meta?.forms.find((f) => f.id === e.target.value)?.name ?? null })}>
                  <option value="">Pick a form</option>
                  {meta?.forms.map((f) => <option key={f.id} value={f.id}>{f.name ?? f.id}</option>)}
                </select>
                <span className="wa-hint">{meta && meta.forms.length === 0 ? 'No active forms on the Page. Make one in Meta Business Suite → Instant forms.' : 'Forms are made in Meta Business Suite.'}</span>
              </label>
            )}
            {ad.goal === 'calls' && (
              <label className="wa-field" style={{ maxWidth: 320 }}>
                <span className="wa-label">Number to call</span>
                <input className="crm-input" value={ad.phone ?? ''} disabled={locked} onChange={(e) => set({ phone: e.target.value })} placeholder="+91 91623 21859" inputMode="tel" />
              </label>
            )}
            {ad.goal === 'web' && (
              <label className="wa-field">
                <span className="wa-label">Page on the website</span>
                <input className="crm-input" value={ad.pagePath ?? ''} disabled={locked} onChange={(e) => set({ pagePath: e.target.value })} placeholder={`e.g. /urology (empty: ${meta?.siteUrl?.replace(/^https?:\/\//, '') ?? 'home page'})`} />
              </label>
            )}
          </section>

          <section className="crm-card mad-sec">
            <h2 className="crm-h2">2 · Who sees it</h2>
            <div className="mad-places">
              <span className="wa-label">Places</span>
              <ul>
                {ad.places.map((p, i) => (
                  <li key={p.name + i}>
                    <strong>{p.name}</strong>
                    <select className="crm-select" aria-label={`Distance around ${p.name}`} value={p.km} disabled={locked}
                      onChange={(e) => set({ places: ad.places.map((x, j) => (j === i ? { ...x, km: Number(e.target.value) } : x)) })}>
                      {KMS.map((k) => <option key={k} value={k}>{k} km around</option>)}
                    </select>
                    {!locked && <button type="button" className="mad-x" aria-label={`Remove ${p.name}`} onClick={() => set({ places: ad.places.filter((_, j) => j !== i) })}><XIcon size={15} aria-hidden /></button>}
                  </li>
                ))}
              </ul>
              {!locked && free.length > 0 && (
                <select className="crm-select" value="" aria-label="Add a place" onChange={(e) => { const p = free.find((x) => x.name === e.target.value); if (p) set({ places: [...ad.places, { ...p, km: 15 }] }); }}>
                  <option value="">+ Add a place</option>
                  {free.map((p) => <option key={p.name} value={p.name}>{p.name}</option>)}
                </select>
              )}
            </div>
            <div className="wa-grid">
              <div className="wa-field">
                <span className="wa-label">Age</span>
                <div className="mad-row">
                  <select className="crm-select" aria-label="Youngest" value={ad.ageMin} disabled={locked} onChange={(e) => set({ ageMin: Number(e.target.value) })}>
                    {AGES.filter((a) => a < 65).map((a) => <option key={a} value={a}>{a}</option>)}
                  </select>
                  <span>to</span>
                  <select className="crm-select" aria-label="Oldest" value={ad.ageMax} disabled={locked} onChange={(e) => set({ ageMax: Number(e.target.value) })}>
                    {AGES.filter((a) => a > 18).map((a) => <option key={a} value={a}>{a === 65 ? '65+' : a}</option>)}
                  </select>
                </div>
              </div>
              <fieldset className="wa-field mad-fieldset">
                <legend className="wa-label">Languages</legend>
                <div className="mad-row">
                  {LANGS.map((l) => (
                    <label key={l.k} className="mad-check">
                      <input type="checkbox" checked={ad.languages.includes(l.k)} disabled={locked}
                        onChange={(e) => set({ languages: e.target.checked ? [...ad.languages, l.k] : ad.languages.filter((x) => x !== l.k) })} /> {l.l}
                    </label>
                  ))}
                </div>
              </fieldset>
            </div>
            <p className="crm-sub" style={{ margin: 0 }}>Meta doesn&apos;t let health ads pick people by illness or by interest in a condition. Place, age and language are what&apos;s allowed; the ad&apos;s words find the right people.</p>
          </section>

          <section className="crm-card mad-sec">
            <div className="so-bar">
              <h2 className="crm-h2" style={{ margin: 0, flex: 1 }}>3 · The ad</h2>
              {!locked && (meta?.posts.length ?? 0) > 0 && (
                <select className="crm-select" value="" disabled={busy} aria-label="Use a post from Publish" onChange={(e) => void fromPost(e.target.value)} style={{ maxWidth: 280 }}>
                  <option value="">Use a post from Publish…</option>
                  {meta!.posts.map((p) => <option key={p.id} value={p.id}>{p.body.slice(0, 70) || 'No text'}</option>)}
                </select>
              )}
            </div>
            <div className="mad-ad">
              <div className="mad-pic">
                {ad.picture ? (
                  // eslint-disable-next-line @next/next/no-img-element
                  <img src={ad.picture.url} alt="The ad's picture" />
                ) : <span>Square picture, 1080 × 1080</span>}
                {!locked && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => fileRef.current?.click()}><ImagePlus size={15} aria-hidden /> {ad.picture ? 'Change' : 'Add picture'}</button>}
                <input ref={fileRef} type="file" accept="image/jpeg,image/png" hidden onChange={(e) => { const f = e.target.files?.[0]; if (f) void upload(f); }} />
              </div>
              <div className="mad-ad-fields">
                <label className="wa-field">
                  <span className="wa-label">Text</span>
                  <textarea className="crm-input" rows={5} value={ad.text} disabled={locked} onChange={(e) => set({ text: e.target.value })}
                    placeholder="What the hospital offers, in Hindi, English or both. Say what you treat, not what the reader has." />
                </label>
                <label className="wa-field">
                  <span className="wa-label">Headline</span>
                  <input className="crm-input" value={ad.headline ?? ''} disabled={locked} onChange={(e) => set({ headline: e.target.value })} maxLength={120} placeholder="Laser stone treatment in Purnia" />
                  <span className="wa-hint">Button: {goal.button}</span>
                </label>
              </div>
            </div>
          </section>

          <section className="crm-card mad-sec">
            <h2 className="crm-h2">4 · Budget and dates</h2>
            <div className="mad-budget-grid">
              <label className="wa-field">
                <span className="wa-label">Per day ({meta?.currency === 'INR' || !meta ? '₹' : meta.currency})</span>
                <input className="crm-input" inputMode="numeric" value={ad.dailyBudget || ''} disabled={locked} onChange={(e) => set({ dailyBudget: Number(e.target.value.replace(/[^\d]/g, '')) || 0 })} />
              </label>
              <label className="wa-field">
                <span className="wa-label">Starts</span>
                <input className="crm-input" type="date" value={ad.startOn ?? ''} disabled={locked} onChange={(e) => set({ startOn: e.target.value })} />
              </label>
              <label className="wa-field">
                <span className="wa-label">Ends</span>
                <input className="crm-input" type="date" value={ad.endOn ?? ''} disabled={locked || !ad.endOn} onChange={(e) => set({ endOn: e.target.value })} />
                <label className="mad-check"><input type="checkbox" checked={!ad.endOn} disabled={locked}
                  onChange={(e) => set({ endOn: e.target.checked ? null : new Date(Date.parse(ad.startOn ?? new Date().toISOString().slice(0, 10)) + 13 * 864e5).toISOString().slice(0, 10) })} /> No end date</label>
              </label>
            </div>
            <p style={{ margin: 0 }}>
              {ad.endOn && days && days > 0
                ? <>At most <strong>{money.format(ad.dailyBudget * days)}</strong> in total, over {days} day{days === 1 ? '' : 's'} ({dl(ad.startOn)} to {dl(ad.endOn)}).</>
                : <>Spends up to <strong>{money.format(ad.dailyBudget)} a day</strong> until someone stops it.</>}
            </p>
          </section>

          {!locked && (
            <div className="mad-actions">
              <button type="button" className="crm-btn" onClick={() => void next()}><Check size={16} aria-hidden /> Check before publishing</button>
              <button type="button" className="crm-btn is-secondary" onClick={() => void close()}>Save and close</button>
              <button type="button" className="crm-btn is-secondary" onClick={() => void remove()}><Trash2 size={15} aria-hidden /> Delete draft</button>
              {check && check.problems.length > 0 && !dirty && <span className="crm-sub"><AlertTriangle size={13} aria-hidden /> {check.problems.length} thing{check.problems.length === 1 ? '' : 's'} to fix before it can go</span>}
            </div>
          )}
        </div>

        <aside className="mad-side" aria-label="Preview">
          <div className="crm-chips">
            <button type="button" className="crm-chip" aria-pressed={view === 'fb'} onClick={() => setView('fb')}>Facebook feed</button>
            <button type="button" className="crm-chip" aria-pressed={view === 'ig'} onClick={() => setView('ig')}>Instagram feed</button>
          </div>
          <div className="crm-card mad-preview">
            <div className="mad-pv-head">
              <span className="mad-pv-av" aria-hidden>{(meta?.page ?? 'G').slice(0, 1)}</span>
              <div><strong>{view === 'fb' ? meta?.page ?? 'Your Page' : meta?.instagram ?? 'your_account'}</strong><span>Sponsored</span></div>
            </div>
            {view === 'fb' && <p className="mad-pv-text">{ad.text || <span className="crm-sub">The text shows here.</span>}</p>}
            <div className="mad-pv-pic">
              {ad.picture ? (
                // eslint-disable-next-line @next/next/no-img-element
                <img src={ad.picture.url} alt="" />
              ) : <span>Picture</span>}
            </div>
            <div className="mad-pv-cta">
              <div><span>{ad.goal === 'whatsapp' ? 'WHATSAPP' : ad.goal === 'web' ? (meta?.siteUrl ?? '').replace(/^https?:\/\//, '').toUpperCase() : ad.goal === 'calls' ? 'CALL' : 'FORM ON FACEBOOK'}</span><strong>{ad.headline || 'Headline'}</strong></div>
              <span className="mad-pv-btn">{goal.button}</span>
            </div>
            {view === 'ig' && <p className="mad-pv-text"><strong>{meta?.instagram ?? 'your_account'}</strong> {ad.text}</p>}
          </div>
          <div className="crm-card mad-sec" style={{ gap: 6 }}>
            <strong>Counted in the CRM</strong>
            <span className="crm-sub">The ad gets its own tracked code when it is published. {ad.goal === 'whatsapp' ? 'WhatsApp chats from it land in the Leads inbox as "Ad", and patients who come in are counted against it.' : ad.goal === 'form' ? 'Form entries come into Lead forms and are counted against it.' : ad.goal === 'web' ? 'Website visits carry the code, so enquiries from the site are counted against it.' : 'Calls show in Meta; mark callers who come in so they count.'}</span>
          </div>
        </aside>
      </div>
    </div>
  );
}

/** Social → Ads → Check before publishing: the most it can spend, what goes to Meta, the checks, then publish. */
export function AdCheckView({ id, canEdit, toast, onBack, onDone }: { id: string; canEdit: boolean; toast: (m: string) => void; onBack: () => void; onDone: () => void }) {
  const meta = useMeta();
  const [ad, setAd] = useState<Ad | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [start, setStart] = useState<'paused' | 'active'>('paused');
  const [sure, setSure] = useState(false);
  const [busy, setBusy] = useState(false);
  const [fail, setFail] = useState<string | null>(null);
  const load = useCallback(async () => {
    try { setAd(await crm.get<Ad>(`/api/v1/social/meta-ads/ads/${id}`)); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [id]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  if (error && !ad) return <ErrorBox message={error} onRetry={load} />;
  if (!ad || !ad.check) return <Skeleton h={600} />;
  const money = moneyFmt(meta?.currency ?? 'INR', 0);
  const c = ad.check;
  const goal = GOAL_LIST.find((g) => g.k === ad.goal)!;
  const max = c.maxSpend != null ? money.format(c.maxSpend) : null;
  const langs = ad.languages.map((l) => LANGS.find((x) => x.k === l)?.l ?? l).join(' and ') || 'Any language';

  const publish = async () => {
    setBusy(true); setFail(null);
    try {
      await crm.post(`/api/v1/social/meta-ads/ads/${ad.id}/publish`, { start, confirm: true });
      toast(start === 'active' ? 'Published. Meta reviews it, then it starts.' : 'Published, paused. Switch it on in Ads when you are ready.');
      onDone();
    } catch (e) { setFail(friendlyError(e)); void load(); } finally { setBusy(false); }
  };

  return (
    <div className="mad-page mad-narrow">
      <div className="mad-head">
        <button type="button" className="wa-link" onClick={onBack}><ArrowLeft size={15} aria-hidden /> Back to the ad</button>
        <h2 className="crm-h1" style={{ margin: 0, fontSize: 24 }}>Check before publishing</h2>
      </div>
      <section className="mad-spend">
        <div>
          <span>The most this can spend</span>
          <strong>{max ?? `${money.format(ad.dailyBudget)} a day`}</strong>
          <span>{max ? `${money.format(ad.dailyBudget)} a day for ${c.days} days, ${dl(ad.startOn)} to ${dl(ad.endOn)}.` : 'No end date: it keeps spending until someone pauses it.'} Charged by Meta to the payment method on the ad account.</span>
        </div>
        <div className="mad-spend-note">
          <span>Payment method and invoices are in Meta&apos;s billing; NexMarket can&apos;t add or change them.</span>
          <span>Meta usually reviews a new ad within a few hours before it can run.</span>
        </div>
      </section>

      <div className="mad-split">
        <section className="crm-card mad-sec mad-main">
          <h2 className="crm-h2">What goes to Meta</h2>
          <dl className="mad-dl">
            <div><dt>Campaign</dt><dd>{ad.name}</dd></div>
            <div><dt>Goal</dt><dd>{goal.title}{ad.goal === 'form' && ad.formName ? ` · ${ad.formName}` : ad.goal === 'calls' && ad.phone ? ` · ${ad.phone}` : ''}</dd></div>
            <div><dt>Where</dt><dd>{ad.places.map((p) => `${p.km} km around ${p.name}`).join(', ') || '—'}</dd></div>
            <div><dt>Who</dt><dd>Age {ad.ageMin}–{ad.ageMax === 65 ? '65+' : ad.ageMax}, {langs}</dd></div>
            <div><dt>Shown on</dt><dd>Facebook and Instagram</dd></div>
            <div><dt>Button</dt><dd>{goal.button}</dd></div>
          </dl>
          <div className="mad-text-block"><span className="wa-label">Text</span><p>{ad.text}</p>{ad.headline && <p><strong>{ad.headline}</strong></p>}</div>
        </section>
        <section className="crm-card mad-sec mad-side">
          <h2 className="crm-h2">Checks</h2>
          <ul className="mad-checks">
            {c.problems.map((x) => <li key={x} className="is-bad"><XIcon size={15} aria-hidden /><span>{x}</span></li>)}
            {c.warnings.map((x) => <li key={x} className="is-warn"><AlertTriangle size={15} aria-hidden /><span>{x}</span></li>)}
            {c.passed.map((x) => <li key={x} className="is-ok"><Check size={15} aria-hidden /><span>{x}</span></li>)}
          </ul>
        </section>
      </div>

      <section className="crm-card mad-sec">
        <div role="radiogroup" aria-label="How it starts" className="mad-start">
          <label className="mad-radio">
            <input type="radio" name="start" checked={start === 'paused'} onChange={() => setStart('paused')} />
            <span><strong>Send it paused</strong><span className="crm-sub">Meta reviews it; nothing spends until someone switches it on in Ads.</span></span>
          </label>
          <label className="mad-radio">
            <input type="radio" name="start" checked={start === 'active'} onChange={() => setStart('active')} />
            <span><strong>Start {ad.startOn ? `on ${dl(ad.startOn)}` : ''} once Meta approves it</strong><span className="crm-sub">Spending begins by itself.</span></span>
          </label>
        </div>
        <label className="mad-check">
          <input type="checkbox" checked={sure} onChange={(e) => setSure(e.target.checked)} />
          <span>I understand this can spend {max ? <>up to <strong>{max}</strong></> : <><strong>{money.format(ad.dailyBudget)} a day</strong> with no end date</>} from the {place()}&apos;s ad account.</span>
        </label>
        {fail && <div className="wa-err"><AlertTriangle size={14} aria-hidden /> {fail}</div>}
        <div className="mad-actions">
          <button type="button" className="crm-btn" disabled={!canEdit || busy || !sure || c.problems.length > 0 || ad.status === 'published'} onClick={() => void publish()}>
            <Send size={16} aria-hidden /> {busy ? 'Publishing… this takes a few seconds' : 'Publish to Meta'}
          </button>
          <button type="button" className="crm-btn is-secondary" onClick={onBack}>Change something</button>
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>
          {canEdit ? 'Every publish, switch and budget change is kept in the campaign’s history with who did it.' : 'You can view ads. Publishing needs Edit on Facebook & Instagram; ask an admin.'}
          {' '}If a step fails, the paused campaign made so far is deleted, so nothing half-made stays in the ad account.
        </p>
      </section>
    </div>
  );
}
