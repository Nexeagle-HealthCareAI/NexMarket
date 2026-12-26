'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import { AlertTriangle, ArrowLeft, Check, Plus, Search, Send, ShieldCheck, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Pill, Skeleton, friendlyError } from '@/components/crm/ui';
import { moneyFmt } from '@/components/crm/social/shared';
import { DRAFT_STATUS, gLen, type GDraft, type GKeyword, type GMeta } from './types';
import { GAdPreview } from './GAdsApprove';

interface Idea { text: string; searches?: number | null; intent?: string; lang?: string; low?: number | null; high?: number | null }
const n0 = new Intl.NumberFormat('en-IN');

/**
 * A new Google Search campaign, step by step: what people should do, where and in which language, keywords, the ad, budget
 * and dates. Saved as you type; the checks on the right must be clear before it can go to the doctor.
 */
export function GAdsEditor({ id, meta, toast, onBack, onApprove }: { id: string; meta: GMeta; toast: (m: string) => void; onBack: () => void; onApprove: (id: string) => void }) {
  const [d, setD] = useState<GDraft | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState<'idle' | 'saving' | 'saved'>('idle');
  const [busy, setBusy] = useState<string | null>(null);
  const pending = useRef<Partial<GDraft>>({});
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const editable = meta.canEdit && d != null && d.status !== 'published';

  const load = useCallback(async () => {
    try { setD(await crm.get<GDraft>(`/api/v1/google/ads/drafts/${id}`)); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [id]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const flush = useCallback(async () => {
    if (timer.current) { clearTimeout(timer.current); timer.current = null; }
    const body = pending.current;
    if (Object.keys(body).length === 0) return true;
    pending.current = {};
    setSaving('saving');
    try {
      const saved = await crm.put<GDraft>(`/api/v1/google/ads/drafts/${id}`, { ...body, noMaxCpc: 'maxCpc' in body && body.maxCpc == null ? true : undefined });
      setD((cur) => (cur ? { ...cur, check: saved.check, status: saved.status } : saved));
      setSaving('saved');
      return true;
    } catch (e) { toast(friendlyError(e)); setSaving('idle'); return false; }
  }, [id, toast]);
  useEffect(() => () => { void flush(); }, [flush]);

  const set = <K extends keyof GDraft>(k: K, v: GDraft[K]) => {
    setD((cur) => (cur ? { ...cur, [k]: v } : cur));
    pending.current = { ...pending.current, [k]: v };
    if (timer.current) clearTimeout(timer.current);
    timer.current = setTimeout(() => void flush(), 900);
  };

  if (error && !d) return <ErrorBox message={error} onRetry={load} />;
  if (!d) return <Skeleton h={700} />;
  const money = moneyFmt(meta.currency, 0);
  const st = DRAFT_STATUS[d.status] ?? DRAFT_STATUS.draft;
  const check = d.check;
  const days = d.endOn ? Math.max(0, Math.round((Date.parse(d.endOn) - Date.parse(d.startOn)) / 864e5) + 1) : 0;

  const submit = async () => {
    if (!(await flush())) return;
    setBusy('submit');
    try { const r = await crm.post<GDraft>(`/api/v1/google/ads/drafts/${id}/submit`, {}); setD(r); toast('Sent to the doctor for approval.'); onApprove(id); }
    catch (e) { toast(friendlyError(e)); await load(); } finally { setBusy(null); }
  };
  const googleCheck = async () => {
    if (!(await flush())) return;
    setBusy('gcheck');
    try { const r = await crm.post<{ ok: boolean; message: string }>(`/api/v1/google/ads/drafts/${id}/google-check`, {}); toast(r.message); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  return (
    <div className="mad-page">
      <div className="mad-head">
        <button type="button" className="wa-link" onClick={() => { void flush(); onBack(); }}><ArrowLeft size={15} aria-hidden /> Google Ads</button>
        <input className="mad-title" value={d.name} disabled={!editable} aria-label="Campaign name" onChange={(e) => set('name', e.target.value)} />
        <Pill tone={st.tone} dot>{st.label}</Pill>
        <span className="crm-sub">{saving === 'saving' ? 'Saving…' : saving === 'saved' ? 'Saved' : ''}</span>
      </div>
      {d.status === 'changes' && d.reviewNote && (
        <div className="mad-banner"><AlertTriangle size={18} aria-hidden /><span><strong>The doctor asked for changes:</strong> {d.reviewNote}</span></div>
      )}
      {d.status === 'failed' && d.error && <div className="mad-banner"><AlertTriangle size={18} aria-hidden /><span><strong>Google refused it:</strong> {d.error}</span></div>}

      <div className="mad-split">
        <div className="mad-main">
          <section className="crm-card mad-sec">
            <h2 className="crm-h2 gads-step"><span>1</span> What people should do</h2>
            <div className="mad-goals gads-goals" role="radiogroup" aria-label="What people should do">
              {([
                ['whatsapp', 'WhatsApp or call (recommended)', 'The ad opens a website page with WhatsApp and call buttons. NexMarket tags the click, so the chat is credited to this campaign.'],
                ['form', 'Fill a form (lead form)', 'Google shows a short form (name and phone). Each one arrives in the Leads inbox as a Google ad lead.'],
                ['calls', 'Call only', 'The ad shows the call button; people can still open the page.'],
              ] as const).map(([k, l, s]) => (
                <button key={k} type="button" role="radio" aria-checked={d.goal === k} className="mad-goal-card" disabled={!editable} onClick={() => set('goal', k)}>
                  <strong>{l}</strong><span>{s}</span>
                </button>
              ))}
            </div>
          </section>

          <section className="crm-card mad-sec">
            <h2 className="crm-h2 gads-step"><span>2</span> Where and in which language</h2>
            <Places d={d} meta={meta} editable={editable} onChange={(p) => set('places', p)} />
            <label className="mad-check"><input type="checkbox" checked={d.presenceOnly} disabled={!editable} onChange={(e) => set('presenceOnly', e.target.checked)} /> Only people who are in these places (not people elsewhere searching about them)</label>
            <div className="mad-row" role="group" aria-label="Languages">
              {meta.languages.map((l) => (
                <label key={l.code} className="mad-check">
                  <input type="checkbox" checked={d.languages.includes(l.code)} disabled={!editable}
                    onChange={(e) => set('languages', e.target.checked ? [...d.languages, l.code] : d.languages.filter((x) => x !== l.code))} /> {l.label}
                </label>
              ))}
            </div>
          </section>

          <section className="crm-card mad-sec">
            <h2 className="crm-h2 gads-step"><span>3</span> Keywords</h2>
            <Keywords list={d.keywords} editable={editable} onChange={(k) => set('keywords', k)} />
            <label className="crm-field">
              <span className="wa-label">Never show for searches with (comma separated)</span>
              <input className="crm-input" value={d.negatives} disabled={!editable} onChange={(e) => set('negatives', e.target.value)} />
            </label>
          </section>

          <section className="crm-card mad-sec">
            <div className="so-bar"><h2 className="crm-h2 gads-step" style={{ margin: 0, flex: 1 }}><span>4</span> The ad</h2><span className="crm-sub">3 to 15 headlines (30 letters each), 2 to 4 descriptions (90). Google mixes them.</span></div>
            <Lines label="Headline" list={d.headlines} max={30} min={3} most={15} editable={editable} onChange={(v) => set('headlines', v)} />
            <Lines label="Description" list={d.descriptions} max={90} min={2} most={4} editable={editable} onChange={(v) => set('descriptions', v)} />
            {d.goal !== 'calls' && (
              <label className="crm-field">
                <span className="wa-label">Page the ad opens</span>
                <select className="crm-select" value={d.pagePath ?? ''} disabled={!editable} onChange={(e) => set('pagePath', e.target.value || null)}>
                  <option value="">Pick a page</option>
                  {d.pagePath && !meta.pages.some((p) => p.path === d.pagePath) && <option value={d.pagePath}>{d.pagePath}</option>}
                  {meta.pages.map((p) => <option key={p.path} value={p.path}>{p.path} ({n0.format(p.visits)} visits)</option>)}
                </select>
              </label>
            )}
            <div className="mad-row">
              <label className="mad-check"><input type="checkbox" checked={d.callButton || d.goal === 'calls'} disabled={!editable || d.goal === 'calls'} onChange={(e) => set('callButton', e.target.checked)} /> Show a call button with</label>
              <input className="crm-input" style={{ maxWidth: 180 }} value={d.phone ?? ''} disabled={!editable} aria-label="Phone number for the call button" onChange={(e) => set('phone', e.target.value)} />
            </div>
          </section>

          <section className="crm-card mad-sec">
            <h2 className="crm-h2 gads-step"><span>5</span> Budget and dates</h2>
            <div className="gads-grid4">
              <label className="crm-field"><span className="wa-label">Daily budget (₹)</span>
                <input className="crm-input" inputMode="numeric" value={d.dailyBudget || ''} disabled={!editable} onChange={(e) => set('dailyBudget', Number(e.target.value.replace(/\D/g, '')) || 0)} /></label>
              <label className="crm-field"><span className="wa-label">Starts</span>
                <input className="crm-input" type="date" value={d.startOn} disabled={!editable} onChange={(e) => e.target.value && set('startOn', e.target.value)} /></label>
              <label className="crm-field"><span className="wa-label">Ends</span>
                <input className="crm-input" type="date" value={d.endOn ?? ''} disabled={!editable} onChange={(e) => set('endOn', e.target.value || null)} /></label>
              <label className="crm-field"><span className="wa-label">Most per click (₹)</span>
                <input className="crm-input" inputMode="numeric" value={d.maxCpc ?? ''} disabled={!editable} onChange={(e) => set('maxCpc', e.target.value ? Number(e.target.value.replace(/\D/g, '')) : null)} /></label>
            </div>
            {days > 0 && (
              <div className="gads-note"><strong>At most {money.format(days * d.dailyBudget)} in total</strong> ({days} days × {money.format(d.dailyBudget)}). Google may spend up to twice the daily budget on a busy day, but never more than the daily budget × the days in a month.</div>
            )}
          </section>
        </div>

        <aside className="mad-side">
          <section className="crm-card mad-sec">
            <h2 className="crm-h2">How it looks on Google</h2>
            <GAdPreview d={d} />
            <span className="crm-sub">One of the mixes Google may show. Phone screens show fewer headlines.</span>
          </section>
          <section className="crm-card mad-sec">
            <h2 className="crm-h2">Checks</h2>
            {!check ? <Skeleton h={80} /> : (
              <ul className="mad-checks">
                {check.problems.map((p) => <li key={p} className="is-bad"><X size={15} aria-hidden /> {p}</li>)}
                {check.passed.map((p) => <li key={p} className="is-ok"><Check size={15} aria-hidden /> {p}</li>)}
                {check.warnings.map((p) => <li key={p} className="is-warn"><AlertTriangle size={15} aria-hidden /> {p}</li>)}
              </ul>
            )}
            {editable && (
              <>
                <button type="button" className="crm-btn" disabled={!check || check.problems.length > 0 || busy != null || d.status === 'review'} onClick={() => void submit()}>
                  <Send size={15} aria-hidden /> {d.status === 'review' ? 'With the doctor' : 'Send to the doctor for approval'}
                </button>
                <button type="button" className="crm-btn is-secondary is-sm" disabled={!check || check.problems.length > 0 || busy != null || !meta.ready} onClick={() => void googleCheck()}>
                  <ShieldCheck size={14} aria-hidden /> Ask Google to check it (nothing is made)
                </button>
                <span className="crm-sub">{check && check.problems.length > 0 ? 'Fix the red items first. ' : ''}Nothing goes to Google until the doctor approves it.</span>
              </>
            )}
          </section>
        </aside>
      </div>
    </div>
  );
}

function Places({ d, meta, editable, onChange }: { d: GDraft; meta: GMeta; editable: boolean; onChange: (p: GDraft['places']) => void }) {
  const unused = meta.places.filter((p) => !d.places.some((x) => x.name === p.name));
  return (
    <div className="mad-places">
      <ul>
        {d.places.map((p, i) => (
          <li key={p.name + i}>
            <strong>{p.name}</strong>
            <select className="crm-select" value={p.km} disabled={!editable} aria-label={`Distance around ${p.name}`}
              onChange={(e) => onChange(d.places.map((x, j) => (j === i ? { ...x, km: Number(e.target.value) } : x)))}>
              {[5, 10, 15, 20, 25, 30, 40, 50, 65, 80].map((k) => <option key={k} value={k}>{k} km around</option>)}
            </select>
            {editable && <button type="button" className="mad-x" aria-label={`Remove ${p.name}`} onClick={() => onChange(d.places.filter((_, j) => j !== i))}><X size={16} aria-hidden /></button>}
          </li>
        ))}
      </ul>
      {editable && unused.length > 0 && (
        <select className="crm-select" value="" aria-label="Add a place" onChange={(e) => {
          const p = meta.places.find((x) => x.name === e.target.value);
          if (p) onChange([...d.places, { name: p.name, lat: p.lat, lng: p.lng, km: 15 }]);
        }}>
          <option value="">+ Add a place</option>
          {unused.map((p) => <option key={p.name} value={p.name}>{p.name}</option>)}
        </select>
      )}
    </div>
  );
}

function Keywords({ list, editable, onChange }: { list: GKeyword[]; editable: boolean; onChange: (k: GKeyword[]) => void }) {
  const [text, setText] = useState('');
  const [ideas, setIdeas] = useState<Idea[] | null>(null);
  const [q, setQ] = useState('');
  const add = (k: GKeyword) => {
    const t = k.text.trim().toLowerCase();
    if (t.length < 2 || list.some((x) => x.text === t)) return;
    onChange([...list, { ...k, text: t }]);
  };
  const find = async (query: string) => {
    try { setIdeas(await crm.get<Idea[]>(`/api/v1/google/ads/keyword-ideas${query.trim().length >= 2 ? `?q=${encodeURIComponent(query.trim())}` : ''}`)); } catch { setIdeas([]); }
  };
  return (
    <div className="mad-sec" style={{ gap: 10 }}>
      {list.length === 0 ? <span className="crm-sub">No keywords yet.</span> : (
        <ul className="gads-kws">
          {list.map((k) => (
            <li key={k.text}>
              <strong>{k.text}</strong>
              <span className="crm-sub">{k.searches ? `${n0.format(k.searches)} searches a month` : ''}{k.low != null && k.high != null ? ` · ₹${k.low}–₹${k.high} a click` : ''}</span>
              {editable && <button type="button" className="mad-x" aria-label={`Remove ${k.text}`} onClick={() => onChange(list.filter((x) => x.text !== k.text))}><X size={15} aria-hidden /></button>}
            </li>
          ))}
        </ul>
      )}
      {editable && (
        <div className="mad-row">
          <input className="crm-input" style={{ flex: '1 1 220px' }} placeholder="Type a keyword, e.g. pathri ka ilaj purnia" value={text} aria-label="New keyword"
            onChange={(e) => setText(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') { add({ text }); setText(''); } }} />
          <button type="button" className="crm-btn is-secondary is-sm" onClick={() => { add({ text }); setText(''); }}><Plus size={14} aria-hidden /> Add</button>
          <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void find(q)}><Search size={14} aria-hidden /> From Keyword Planner</button>
        </div>
      )}
      {editable && ideas && (
        <div className="gads-ideas">
          <div className="mad-row">
            <input className="crm-input" style={{ flex: 1 }} placeholder="Search the saved keywords" value={q} aria-label="Search the saved keywords"
              onChange={(e) => setQ(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') void find(q); }} />
            <button type="button" className="mad-x" aria-label="Close keyword ideas" onClick={() => setIdeas(null)}><X size={16} aria-hidden /></button>
          </div>
          {ideas.length === 0 ? <span className="crm-sub">No saved keywords with search volumes match. Run Keyword Planner first.</span> : (
            <ul className="gads-kws">
              {ideas.map((i) => {
                const have = list.some((x) => x.text === i.text.toLowerCase());
                return (
                  <li key={i.text}>
                    <strong>{i.text}</strong>
                    <span className="crm-sub">{i.searches ? `${n0.format(i.searches)} a month` : ''}{i.low != null && i.high != null ? ` · ₹${i.low}–₹${i.high}` : ''}{i.intent === 'learn' ? ' · reading only' : ''}</span>
                    <button type="button" className="crm-btn is-secondary is-sm" disabled={have} onClick={() => add({ text: i.text, searches: i.searches, low: i.low, high: i.high })}>{have ? 'Added' : 'Add'}</button>
                  </li>
                );
              })}
            </ul>
          )}
        </div>
      )}
    </div>
  );
}

function Lines({ label, list, max, min, most, editable, onChange }: { label: string; list: string[]; max: number; min: number; most: number; editable: boolean; onChange: (v: string[]) => void }) {
  const rows = list.length >= min ? list : [...list, ...Array(min - list.length).fill('')];
  return (
    <div className="gads-lines">
      {rows.map((v, i) => {
        const n = gLen(v);
        return (
          <div key={i} className="mad-row">
            <input className={`crm-input${n > max ? ' is-bad' : ''}`} style={{ flex: 1 }} value={v} disabled={!editable} aria-label={`${label} ${i + 1}`}
              onChange={(e) => onChange(rows.map((x, j) => (j === i ? e.target.value : x)))} />
            <span className={`gads-count${n > max ? ' is-bad' : ''}`}>{n}/{max}</span>
            {editable && rows.length > min && <button type="button" className="mad-x" aria-label={`Remove ${label.toLowerCase()} ${i + 1}`} onClick={() => onChange(rows.filter((_, j) => j !== i))}><X size={15} aria-hidden /></button>}
          </div>
        );
      })}
      {editable && rows.length < most && <button type="button" className="crm-btn is-secondary is-sm" style={{ alignSelf: 'flex-start' }} onClick={() => onChange([...rows, ''])}><Plus size={14} aria-hidden /> {label}</button>}
    </div>
  );
}
