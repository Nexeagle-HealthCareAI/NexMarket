'use client';

import { useEffect, useMemo, useRef, useState } from 'react';
import { CalendarClock, Check, Download, Film, Plus, RotateCcw, Send, SkipForward } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Pill, Skeleton, friendlyError, useCopy, useLoader, type Tone } from '@/components/crm/ui';
import { drawCard, drawFrame, ensureFonts, recordAnimation, recordType, type PostArt } from '@/components/crm/google/gpostArt';
import type { Channel, Flag } from './shared';
import { BrandAsked } from './BrandAsked';

interface Result { platform: string; status: string; url?: string | null; at?: string | null; views?: number | null; likes?: number | null; comments?: number | null; shares?: number | null; leads: number; booked: number; targetId?: string | null; mode?: string | null }
interface Similar { id: string; day: string; topic: string; kind: string; score: number }
export interface WeekItem {
  id: string; day: string; time: string; week: string; topic: string; search: string; areas: string[]; lang: string; title: string; points: string[];
  style: string; pagePath?: string | null; channels: Channel[]; status: string; note?: string | null; approvedBy?: string | null; approvedAt?: string | null;
  hubPostId?: string | null; hubStatus?: string | null; hubScheduledAt?: string | null; hasPicture: boolean; results: Result[]; leads: number; booked: number; views: number; flags: Flag[];
}
interface WeekRow { week: string; posts: number; approved: number; waiting: number; platforms: number; posted: number; views: number; likes: number; leads: number; booked: number }
interface ChanDef { key: string; label: string; max: number; ads: boolean; here: boolean }
interface WeeklyRes { items: WeekItem[]; weeks: WeekRow[]; thisWeek: string; doctor: { name: string; title: string }; channels: ChanDef[]; canEdit: boolean; canApprove: boolean }

export const PLAN_STATUS: Record<string, { l: string; tone: Tone }> = {
  draft: { l: 'Draft', tone: 'neutral' }, waiting: { l: 'Waiting for approval', tone: 'warn' }, sent_back: { l: 'Sent back', tone: 'bad' },
  approved: { l: 'Approved', tone: 'info' }, scheduled: { l: 'Scheduled', tone: 'info' }, recorded: { l: 'Recorded', tone: 'info' },
  out: { l: 'Out on every platform', tone: 'ok' }, skipped: { l: 'Set aside', tone: 'neutral' },
};
const LANGS = [{ k: 'hi', l: 'हिन्दी' }, { k: 'hinglish', l: 'Hinglish' }, { k: 'bn', l: 'বাংলা' }, { k: 'ur', l: 'اردو' }, { k: 'en', l: 'English' }];

const d8 = (d: string) => new Date(`${d}T00:00:00`);
export const dayLabel = (d: string) => d8(d).toLocaleDateString('en-IN', { weekday: 'short', day: 'numeric', month: 'short' });
export const weekLabel = (w: string) => {
  const m = d8(w); const e = new Date(m); e.setDate(e.getDate() + 6);
  const f = (x: Date) => x.toLocaleDateString('en-IN', { day: 'numeric', month: 'short' });
  return `${f(m)} to ${f(e)}`;
};
const n = (x: number) => x.toLocaleString('en-IN');

/** The card as a JPG (Instagram takes JPG only), from the same drawing as Google posts. */
function cardJpg(a: PostArt): Promise<Blob> {
  const c = document.createElement('canvas');
  drawCard(c, a);
  return new Promise((ok, bad) => c.toBlob((b) => (b ? ok(b) : bad(new Error('The card could not be made.'))), 'image/jpeg', 0.92));
}
function save(blob: Blob, name: string) {
  const u = URL.createObjectURL(blob);
  const a = document.createElement('a'); a.href = u; a.download = name; a.click();
  setTimeout(() => URL.revokeObjectURL(u), 4000);
}

/**
 * This week: two posts a week, each ready for every platform, approved by the doctor, then scheduled through
 * Social → Publish or posted by hand and marked here with the numbers it got. Past weeks show what each brought.
 */
export function BrandWeekly({ toast, view = 'week', onAllPosts }: { toast: (m: string) => void; view?: 'week' | 'posts'; onAllPosts?: () => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<WeeklyRes>('/api/v1/brand/weekly?weeks=12'), []);
  const [open, setOpen] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);
  const [seed, setSeed] = useState<{ topic: string; search: string } | null>(null);
  const [plat, setPlat] = useState<string>(() => { try { return localStorage.getItem('bs-posts-plat') ?? ''; } catch { return ''; } });
  const [copyToast, copy] = useCopy(toast);
  const pickPlat = (p: string) => { setPlat(p); try { localStorage.setItem('bs-posts-plat', p); } catch { /* private mode */ } };

  const groups = useMemo(() => {
    if (!data) return [];
    const m = new Map<string, WeekItem[]>();
    for (const i of data.items) { if (!m.has(i.week)) m.set(i.week, []); m.get(i.week)!.push(i); }
    return [...m.entries()].sort((a, b) => b[0].localeCompare(a[0])).map(([w, items]) => ({ w, items: items.sort((a, b) => a.day.localeCompare(b.day)) }));
  }, [data]);

  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={520} />;
  if (!data) return null;

  const item = open ? data.items.find((i) => i.id === open) : null;
  if (item || adding) {
    return <PostEditor key={item?.id ?? 'new'} item={item ?? null} seed={item ? null : seed} res={data} toast={toast}
      onBack={() => { setOpen(null); setAdding(false); setSeed(null); void reload(); }} onSaved={(id) => { setAdding(false); setSeed(null); setOpen(id); void reload(); }} reload={reload} />;
  }

  const cur = data.weeks.find((w) => w.week === data.thisWeek);
  const shown = view === 'week' ? groups.filter((g) => g.w >= data.thisWeek).slice(-2) : groups;
  const used = data.channels.filter((c) => data.items.some((i) => i.channels.some((x) => x.platform === c.key && x.on && x.text)));

  const weekCards = shown.map((g) => {
    const w = data.weeks.find((x) => x.week === g.w);
    const items = plat ? g.items.filter((i) => i.channels.some((c) => c.platform === plat && c.on && c.text)) : g.items;
    return (
      <section key={g.w} className="crm-card">
        <div className="crm-card-head">
          <strong>{weekLabel(g.w)}{g.w === data.thisWeek ? ' · this week' : ''}</strong>
          <span style={{ flex: 1 }} />
          {w && <span className="crm-sub">{w.posted} of {w.platforms} platforms posted · {n(w.views)} views · {w.likes} likes · {w.leads} leads · {w.booked} came</span>}
        </div>
        {view === 'posts' && plat ? (
          <div className="bs-stack" style={{ gap: 12 }}>
            {items.length === 0 && <span className="crm-sub">Nothing for {label(data.channels, plat)} this week.</span>}
            {items.map((i) => {
              const st = PLAN_STATUS[i.status] ?? PLAN_STATUS.draft;
              const c = i.channels.find((x) => x.platform === plat)!;
              const r = i.results.find((x) => x.platform === plat);
              const ok = ['approved', 'scheduled', 'out'].includes(i.status);
              return (
                <div key={i.id} className="bs-plat-post">
                  <div className="bs-plat-post-head">
                    <span className="bs-week-day">{dayLabel(i.day)} <span className="crm-sub">{i.time}</span></span>
                    <strong style={{ flex: 1, minWidth: 0 }}>{i.title || i.topic}</strong>
                    <Pill tone={st.tone}>{st.l}</Pill>
                    {r?.status === 'posted' && <Pill tone="ok">Posted</Pill>}
                    <button type="button" className="crm-btn is-sm" onClick={() => void copy(c.text, `${label(data.channels, plat)} text`)}>Copy</button>
                    <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setOpen(i.id)}>Open</button>
                  </div>
                  {!ok && <span className="crm-sub bs-over">Not approved yet. Wait for the doctor before posting.</span>}
                  <pre className="bs-plat-text">{c.text}</pre>
                </div>
              );
            })}
          </div>
        ) : (
          <div className="bs-week-list">
            {items.map((i) => {
              const st = PLAN_STATUS[i.status] ?? PLAN_STATUS.draft;
              const on = i.results.length ? i.results : i.channels.filter((c) => c.on && c.text).map((c) => ({ platform: c.platform, status: 'ready' } as Result));
              return (
                <button key={i.id} type="button" className="bs-week-item" onClick={() => setOpen(i.id)}>
                  <span className="bs-week-day">{dayLabel(i.day)}<br /><span className="crm-sub">{i.time}</span></span>
                  <span className="bs-week-main">
                    <strong>{i.title || i.topic}</strong>
                    <span className="crm-sub">{i.search}{i.areas.length ? ` · ${i.areas.join(', ')}` : ''}</span>
                    <span className="bs-plat-row">
                      {on.map((r) => <span key={r.platform} className={`bs-plat ${r.status === 'posted' ? 'is-done' : r.status === 'failed' ? 'is-bad' : ''}`}>{r.status === 'posted' && <Check size={11} aria-hidden />}{label(data.channels, r.platform)}</span>)}
                    </span>
                  </span>
                  <span className="bs-week-side">
                    <Pill tone={st.tone}>{st.l}</Pill>
                    {i.views + i.leads > 0 && <span className="crm-sub">{n(i.views)} views · {i.leads} leads</span>}
                    {i.flags.length > 0 && <span className="crm-sub bs-over">{i.flags.length} to change</span>}
                  </span>
                </button>
              );
            })}
          </div>
        )}
      </section>
    );
  });

  if (view === 'posts') {
    return (
      <div className="bs-stack">
        <div className="crm-card-head">
          <h2 className="crm-h" style={{ margin: 0 }}>Posts by week</h2>
          <span style={{ flex: 1 }} />
          {data.canEdit && <button type="button" className="crm-btn is-sm" onClick={() => setAdding(true)}><Plus size={15} aria-hidden /> New post</button>}
        </div>
        <div className="crm-chips" role="group" aria-label="Platform">
          <button type="button" className="crm-chip" aria-pressed={!plat} onClick={() => pickPlat('')}>All platforms</button>
          {used.map((c) => <button key={c.key} type="button" className="crm-chip" aria-pressed={plat === c.key} onClick={() => pickPlat(c.key)}>{label(data.channels, c.key)}</button>)}
        </div>
        {plat && <span className="crm-sub">Every {label(data.channels, plat)} text, week by week. Copy, paste it in {label(data.channels, plat)}, then open the post to mark it posted.</span>}
        {groups.length === 0 && <Empty title="No posts yet">Two posts a week, each written for every platform. Press New post, or ask Claude to write this week&apos;s.</Empty>}
        {weekCards}
        {copyToast}
      </div>
    );
  }

  return (
    <div className="bs-stack">
      <BrandAsked canEdit={data.canEdit} toast={toast} onWrite={(topic, words) => { setSeed({ topic, search: words.slice(0, 2).join(' ') }); setAdding(true); }} />
      <section className="crm-kpis">
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">This week&apos;s posts</span><span className="crm-kpi-value">{cur?.posts ?? 0}<span className="crm-kpi-unit">of 2</span></span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Platforms posted</span><span className="crm-kpi-value">{cur?.posted ?? 0}<span className="crm-kpi-unit">of {cur?.platforms ?? 0}</span></span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Views this week</span><span className="crm-kpi-value">{n(cur?.views ?? 0)}</span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Leads · came</span><span className="crm-kpi-value">{cur?.leads ?? 0}<span className="crm-kpi-unit">· {cur?.booked ?? 0} came</span></span></div>
      </section>

      <div className="crm-card-head">
        <h2 className="crm-h" style={{ margin: 0 }}>This week and next</h2>
        <span style={{ flex: 1 }} />
        {onAllPosts && <button type="button" className="crm-btn is-secondary is-sm" onClick={onAllPosts}>All posts by week →</button>}
        {data.canEdit && <button type="button" className="crm-btn is-sm" onClick={() => setAdding(true)}><Plus size={15} aria-hidden /> New post</button>}
      </div>
      {shown.length === 0 && <Empty title="Nothing for this week yet">Two posts a week, each written for every platform. Press New post, or ask Claude to write this week&apos;s.</Empty>}
      {weekCards}
    </div>
  );
}

const label = (defs: ChanDef[], k: string) => defs.find((d) => d.key === k)?.label.replace(' (Twitter)', '').replace('Google Business Profile', 'Google') ?? k;

function PostEditor({ item, seed, res, toast, onBack, onSaved, reload }: {
  item: WeekItem | null; seed: { topic: string; search: string } | null; res: WeeklyRes; toast: (m: string) => void; onBack: () => void; onSaved: (id: string) => void; reload: () => Promise<void>;
}) {
  const [f, setF] = useState(() => ({
    day: item?.day ?? res.thisWeek, time: item?.time ?? '18:30', topic: item?.topic ?? seed?.topic ?? '', search: item?.search ?? (seed?.search ? `${seed.search} purnia` : ''), areas: (item?.areas ?? []).join(', '),
    lang: item?.lang ?? 'hi', title: item?.title ?? '', p1: item?.points[0] ?? '', p2: item?.points[1] ?? '', p3: item?.points[2] ?? '',
    style: item?.style ?? 'light', pagePath: item?.pagePath ?? '',
  }));
  const [chans, setChans] = useState<Channel[]>(() => item?.channels ?? ['instagram', 'facebook', 'wachannel', 'wastatus', 'gbp'].map((p) => ({ platform: p, text: '', on: true })));
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState<string | null>(null);
  const [note, setNote] = useState('');
  const [similar, setSimilar] = useState<Similar[]>([]);
  const [progress, setProgress] = useState(0);
  const [copyToast, copy] = useCopy(toast);
  const cardRef = useRef<HTMLCanvasElement>(null);
  const animRef = useRef<HTMLCanvasElement>(null);
  const playing = useRef<number | null>(null);

  const status = item?.status ?? 'draft';
  const editable = res.canEdit && ['draft', 'waiting', 'sent_back'].includes(status);
  const approved = ['approved', 'scheduled', 'out'].includes(status);
  const art: PostArt = useMemo(() => ({
    title: f.title || f.topic, points: [f.p1, f.p2, f.p3].filter((x) => x.trim()), lang: f.lang, style: f.style,
    doctorName: res.doctor.name, doctorTitle: res.doctor.title.split(',')[0] || res.doctor.title,
  }), [f, res.doctor]);

  useEffect(() => {
    let live = true;
    if (cardRef.current) drawCard(cardRef.current, art);
    void ensureFonts().then(() => { if (live && cardRef.current) drawCard(cardRef.current, art); });
    return () => { live = false; };
  }, [art]);
  useEffect(() => () => { if (playing.current) cancelAnimationFrame(playing.current); }, []);

  const set = (k: keyof typeof f, v: string) => { setF((x) => ({ ...x, [k]: v })); setDirty(true); };
  const setChan = (p: string, patch: Partial<Channel>) => { setChans((l) => l.map((c) => (c.platform === p ? { ...c, ...patch } : c))); setDirty(true); };
  const unused = res.channels.filter((c) => !chans.some((x) => x.platform === c.key));

  const body = (submit = false) => ({
    day: f.day, time: f.time, topic: f.topic, search: f.search, areas: f.areas.split(',').map((x) => x.trim()).filter(Boolean), lang: f.lang,
    title: f.title, points: [f.p1, f.p2, f.p3], style: f.style, pagePath: f.pagePath, channels: chans, submit,
  });

  const saveIt = async (submit = false) => {
    setBusy(submit ? 'submit' : 'save');
    try {
      const r = item
        ? await crm.put<{ id: string; similar: Similar[] }>(`/api/v1/brand/weekly/${item.id}`, body(submit))
        : await crm.post<{ id: string; similar: Similar[] }>('/api/v1/brand/weekly', body(submit));
      setSimilar(r.similar); setDirty(false);
      toast(submit ? 'Sent to the doctor for approval.' : 'Saved.');
      if (!item) onSaved(r.id); else await reload();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const step = async (path: string, payload: unknown, msg: string) => {
    if (!item) return;
    setBusy(path);
    try { await crm.post(`/api/v1/brand/weekly/${item.id}/${path}`, payload); toast(msg); await reload(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  /** Puts the card on the Social → Publish post, then schedules it for the post's day and time. */
  const schedule = async () => {
    if (!item?.hubPostId) return;
    setBusy('schedule');
    try {
      await ensureFonts();
      const fd = new FormData(); fd.append('file', await cardJpg(art), 'brand-post.jpg');
      await crm.upload(`/api/v1/social/hub/posts/${item.hubPostId}/picture`, fd);
      await crm.post(`/api/v1/brand/weekly/${item.id}/schedule`, {});
      toast(`Scheduled for ${dayLabel(f.day)}, ${f.time}. Social → Publish posts the connected platforms and lists the rest to post by hand.`);
      await reload();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const play = () => {
    const c = animRef.current; if (!c) return;
    if (playing.current) cancelAnimationFrame(playing.current);
    c.width = 1080; c.height = 1920;
    const ctx = c.getContext('2d')!; const start = performance.now();
    const tick = () => { const t = (performance.now() - start) / 1000; drawFrame(ctx, Math.min(t, 8), art); playing.current = t < 8 ? requestAnimationFrame(tick) : null; };
    void ensureFonts().then(() => { playing.current = requestAnimationFrame(tick); });
  };
  const downloadVideo = async () => {
    if (!recordType()) { toast('This browser cannot record the animation. Try Chrome.'); return; }
    setBusy('video'); setProgress(0);
    try { const v = await recordAnimation(art, setProgress); if (v) save(v, `brand-post-${f.day}.${v.type === 'video/mp4' ? 'mp4' : 'webm'}`); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const st = PLAN_STATUS[status] ?? PLAN_STATUS.draft;
  return (
    <div className="bs-write">
      <div className="bs-write-top">
        <button type="button" className="crm-btn is-ghost is-sm" onClick={onBack}>← All posts</button>
        <Pill tone={st.tone}>{st.l}</Pill>
        {item?.approvedBy && <span className="crm-sub">Approved by {item.approvedBy}</span>}
        {item?.hubScheduledAt && item.hubStatus === 'scheduled' && <span className="crm-sub">Goes out {new Date(item.hubScheduledAt).toLocaleString('en-IN', { dateStyle: 'medium', timeStyle: 'short' })}</span>}
      </div>
      {item?.note && status === 'sent_back' && <div className="bs-banner"><span><strong>The doctor&apos;s note:</strong> {item.note}</span></div>}
      {similar.length > 0 && <div className="bs-banner"><span><strong>Close to earlier ones:</strong> {similar.map((s) => `${s.topic} (${s.kind}, ${dayLabel(s.day)})`).join('; ')}. Pick a different angle so it doesn&apos;t repeat.</span></div>}
      {item && item.flags.length > 0 && <ul className="bs-flags">{item.flags.map((x, k) => <li key={k}><strong>Change:</strong> “{x.text}” <span className="crm-sub">{x.why}</span></li>)}</ul>}

      <div className="bs-split">
        <div className="bs-main bs-stack">
          <section className="crm-card bs-form">
            <div className="bs-form-row">
              <label className="crm-field">Day<input className="crm-input" type="date" value={f.day} disabled={!editable} onChange={(e) => set('day', e.target.value)} /></label>
              <label className="crm-field">Time<input className="crm-input" type="time" value={f.time} disabled={!editable} onChange={(e) => set('time', e.target.value)} /></label>
              <label className="crm-field">Card language<select className="crm-select" value={f.lang} disabled={!editable} onChange={(e) => set('lang', e.target.value)}>{LANGS.map((l) => <option key={l.k} value={l.k}>{l.l}</option>)}</select></label>
            </div>
            <label className="crm-field">What it is about<input className="crm-input" value={f.topic} disabled={!editable} onChange={(e) => set('topic', e.target.value)} /></label>
            <div className="bs-form-row">
              <label className="crm-field">The search it answers<input className="crm-input" value={f.search} disabled={!editable} onChange={(e) => set('search', e.target.value)} placeholder="pathri ka ilaj purnia" /></label>
              <label className="crm-field">Places it names<input className="crm-input" value={f.areas} disabled={!editable} onChange={(e) => set('areas', e.target.value)} placeholder="Purnia, Kishanganj, Siliguri" /></label>
            </div>
            <label className="crm-field">Card headline<input className="crm-input" maxLength={90} value={f.title} disabled={!editable} onChange={(e) => set('title', e.target.value)} /></label>
            {(['p1', 'p2', 'p3'] as const).map((k, i) => (
              <label key={k} className="crm-field">Point {i + 1}<input className="crm-input" maxLength={80} value={f[k]} disabled={!editable} onChange={(e) => set(k, e.target.value)} /></label>
            ))}
            <label className="crm-field">Website page (optional)<input className="crm-input" value={f.pagePath} disabled={!editable} onChange={(e) => set('pagePath', e.target.value)} placeholder="/services/kidney-stone-treatment-in-purnia" /></label>
          </section>

          <section className="crm-card bs-channels" style={{ marginTop: 0, borderTop: 0 }}>
            <h2 className="crm-h" style={{ margin: 0 }}>Each platform&apos;s text</h2>
            {chans.map((c) => {
              const def = res.channels.find((d) => d.key === c.platform);
              const r = item?.results.find((x) => x.platform === c.platform);
              return (
                <div key={c.platform} className="bs-chan">
                  <div className="bs-chan-head">
                    <label className="bs-check"><input type="checkbox" checked={c.on} disabled={!editable} onChange={(e) => setChan(c.platform, { on: e.target.checked })} /> <strong>{def?.label ?? c.platform}</strong>{def?.here && <span className="crm-sub"> · kept here</span>}</label>
                    <span className={`crm-sub ${def && c.text.length > def.max ? 'bs-over' : ''}`}>{c.text.length}{def ? ` / ${def.max}` : ''}
                      {c.text && <button type="button" className="crm-btn is-ghost is-sm" onClick={() => void copy(c.text, 'Text')}>Copy</button>}
                    </span>
                  </div>
                  <textarea className="crm-textarea" rows={Math.min(12, Math.max(3, Math.ceil(c.text.length / 70)))} value={c.text} disabled={!editable} onChange={(e) => setChan(c.platform, { text: e.target.value })} />
                  {approved && item && c.on && c.text && <MarkRow item={item} platform={c.platform} result={r} toast={toast} reload={reload} />}
                </div>
              );
            })}
            {editable && unused.length > 0 && (
              <select className="crm-select bs-topic" value="" onChange={(e) => { if (e.target.value) { setChans((l) => [...l, { platform: e.target.value, text: '', on: true }]); setDirty(true); } }}>
                <option value="">Add a platform…</option>
                {unused.map((c) => <option key={c.key} value={c.key}>{c.label}</option>)}
              </select>
            )}
          </section>
        </div>

        <aside className="bs-side">
          <section className="crm-card bs-art">
            <canvas ref={cardRef} className="bs-card-canvas" aria-label="The card" />
            <div className="bs-tools">
              <button type="button" className="crm-btn is-secondary is-sm" onClick={async () => { await ensureFonts(); save(await cardJpg(art), `brand-post-${f.day}.jpg`); }}><Download size={14} aria-hidden /> Card</button>
              <button type="button" className="crm-btn is-secondary is-sm" onClick={play}><Film size={14} aria-hidden /> Play</button>
              <button type="button" className="crm-btn is-secondary is-sm" disabled={busy === 'video'} onClick={() => void downloadVideo()}><Download size={14} aria-hidden /> {busy === 'video' ? `${Math.round(progress * 100)}%` : 'Animation'}</button>
            </div>
            <canvas ref={animRef} className="bs-anim-canvas" aria-label="The animation" />
            <span className="crm-sub">Diagrams and words only: no photos of the doctor or of patients in promotion.</span>
          </section>

          <section className="crm-card bs-stack" style={{ gap: 10 }}>
            {editable && <button type="button" className="crm-btn is-secondary" disabled={!!busy || (!dirty && !!item)} onClick={() => void saveIt(false)}>{busy === 'save' ? 'Saving…' : 'Save'}</button>}
            {editable && status !== 'waiting' && <button type="button" className="crm-btn" disabled={!!busy} onClick={() => void saveIt(true)}><Send size={15} aria-hidden /> Send for approval</button>}
            {item && status === 'waiting' && res.canApprove && (
              <>
                <button type="button" className="crm-btn" disabled={!!busy || dirty} onClick={() => void step('approve', {}, 'Approved. Schedule it when ready.')}><Check size={15} aria-hidden /> Approve these words</button>
                <textarea className="crm-textarea" rows={2} value={note} onChange={(e) => setNote(e.target.value)} placeholder="What to change, to send it back" />
                <button type="button" className="crm-btn is-secondary" disabled={!!busy || !note.trim()} onClick={() => void step('send-back', { note }, 'Sent back with your note.')}>Send back</button>
              </>
            )}
            {item && status === 'approved' && res.canEdit && item.hubPostId && (
              <button type="button" className="crm-btn" disabled={!!busy} onClick={() => void schedule()}><CalendarClock size={15} aria-hidden /> {busy === 'schedule' ? 'Scheduling…' : `Schedule for ${dayLabel(f.day)}, ${f.time}`}</button>
            )}
            {item && approved && !item.hubPostId && <span className="crm-sub">None of its platforms are in Social → Publish. Post each by hand and mark it below its text.</span>}
            {item && ['approved'].includes(status) && res.canEdit && (item.hubStatus ?? 'draft') === 'draft' && (
              <button type="button" className="crm-btn is-ghost" disabled={!!busy} onClick={() => void step('reopen', {}, 'Back to draft. Send it for approval again after changing it.')}><RotateCcw size={15} aria-hidden /> Reopen to change</button>
            )}
            {item && ['draft', 'sent_back', 'waiting'].includes(status) && res.canEdit && (
              <button type="button" className="crm-btn is-ghost" disabled={!!busy} onClick={() => void step('skip', {}, 'Set aside.')}><SkipForward size={15} aria-hidden /> Set aside</button>
            )}
          </section>
        </aside>
      </div>
      {copyToast}
    </div>
  );
}

/** One platform's mark: its link and the numbers from the app, saved here (and closing it in Social → Publish when it waited for a person). */
function MarkRow({ item, platform, result, toast, reload }: { item: WeekItem; platform: string; result?: Result; toast: (m: string) => void; reload: () => Promise<void> }) {
  const [m, setM] = useState({ url: result?.url ?? '', views: result?.views?.toString() ?? '', likes: result?.likes?.toString() ?? '', comments: result?.comments?.toString() ?? '', shares: result?.shares?.toString() ?? '' });
  const [busy, setBusy] = useState(false);
  const num = (s: string) => (s.trim() === '' ? undefined : Math.max(0, parseInt(s, 10) || 0));
  const go = async () => {
    setBusy(true);
    try {
      await crm.post(`/api/v1/brand/weekly/${item.id}/mark`, { platform, url: m.url || undefined, views: num(m.views), likes: num(m.likes), comments: num(m.comments), shares: num(m.shares) });
      toast('Marked.'); await reload();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const done = result?.status === 'posted';
  return (
    <div className="bs-mark">
      <Pill tone={done ? 'ok' : result?.status === 'failed' ? 'bad' : 'neutral'}>{done ? 'Posted' : result?.status === 'todo' ? 'Post by hand' : result?.status === 'queued' || result?.status === 'posting' ? 'Posting' : result?.status === 'failed' ? 'Failed' : 'Not posted'}</Pill>
      {result && result.leads > 0 && <span className="crm-sub">{result.leads} leads · {result.booked} came</span>}
      <input className="crm-input" placeholder="Link to the post" value={m.url} onChange={(e) => setM({ ...m, url: e.target.value })} />
      {(['views', 'likes', 'comments', 'shares'] as const).map((k) => (
        <input key={k} className="crm-input bs-num" inputMode="numeric" placeholder={k[0].toUpperCase() + k.slice(1)} value={m[k]} onChange={(e) => setM({ ...m, [k]: e.target.value })} />
      ))}
      <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void go()}>{done ? 'Update' : 'Mark posted'}</button>
    </div>
  );
}
