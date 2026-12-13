'use client';

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { CalendarDays, Check, ChevronLeft, Film, Image as ImageIcon, Play, RotateCcw, Send, SkipForward, Sparkles } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, Modal, Pill, Skeleton, type Tone } from '@/components/crm/ui';
import { cardBlob, drawCard, drawFrame, ensureFonts, recordAnimation, recordType, type PostArt } from './gpostArt';
import './gposts.css';

interface Item {
  id: string; day: string; time: string; topic: string; search: string; lang: string; pagePath?: string | null;
  title: string; points: string[]; style: string; status: string; note?: string | null; error?: string | null;
  text: string; picture?: string | null; hubStatus?: string | null; animation?: string | null; animType?: string | null;
  animStatus?: string | null; animError?: string | null; approvedBy?: string | null; approvedAt?: string | null; past: boolean;
}
interface Res {
  on: boolean; days: number[]; time: string; doctor: { name: string; title: string };
  items: Item[]; counts: { waiting: number; planned: number; approved: number; live: number };
}

const DAY = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'];
const SHORT = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
const STATUS: Record<string, { l: string; tone: Tone }> = {
  planned: { l: 'Planned', tone: 'neutral' },
  waiting: { l: 'Waiting for approval', tone: 'warn' },
  sent_back: { l: 'Sent back', tone: 'bad' },
  approved: { l: 'Approved', tone: 'info' },
  live: { l: 'On Google', tone: 'ok' },
  failed: { l: 'Failed', tone: 'bad' },
  skipped: { l: 'Skipped', tone: 'neutral' },
};
const LANGS = [{ k: 'hi', l: 'हिन्दी' }, { k: 'hinglish', l: 'Hinglish' }, { k: 'en', l: 'English' }];

const dateOf = (d: string) => new Date(`${d}T00:00:00`);
const dayLabel = (d: string, time: string) => {
  const x = dateOf(d);
  return `${SHORT[x.getDay()]} ${x.getDate()} ${x.toLocaleString('en-IN', { month: 'short' })}, ${time}`;
};
/** The Monday that starts the week of a day. */
const weekOf = (d: string) => {
  const x = dateOf(d);
  const back = (x.getDay() + 6) % 7;
  x.setDate(x.getDate() - back);
  return x;
};
const weekLabel = (m: Date) => {
  const e = new Date(m); e.setDate(e.getDate() + 6);
  const f = (x: Date) => `${x.getDate()} ${x.toLocaleString('en-IN', { month: 'short' })}`;
  return `${f(m)} to ${f(e)}`;
};

/** Google → Posts: two posts a week on the doctor's Business Profile, written by Vita and approved by the doctor. */
export function GooglePosts({ canEdit, canApprove, toast }: { canEdit: boolean; canApprove: boolean; toast: (m: string) => void }) {
  const [data, setData] = useState<Res | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [rhythm, setRhythm] = useState(false);

  const load = useCallback(async () => {
    try { setData(await crm.get<Res>('/api/v1/google/posts')); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, []);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const plan = async () => {
    setBusy(true);
    try {
      const r = await crm.post<{ added: number; view: Res }>('/api/v1/google/posts/plan', { weeks: 4 });
      setData(r.view);
      toast(r.added ? `${r.added} posts planned. Vita writes them over the next hours.` : 'The next 4 weeks are already planned.');
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  const today = new Date().toISOString().slice(0, 10);
  const groups = useMemo(() => {
    if (!data) return [];
    const upcoming = data.items.filter((i) => !i.past || i.status === 'waiting' || i.status === 'approved');
    const map = new Map<string, { label: string; items: Item[] }>();
    for (const i of upcoming) {
      const m = weekOf(i.day);
      const k = m.toISOString().slice(0, 10);
      if (!map.has(k)) map.set(k, { label: weekLabel(m), items: [] });
      map.get(k)!.items.push(i);
    }
    return [...map.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([, v]) => v);
  }, [data]);
  const earlier = useMemo(() => (data ? data.items.filter((i) => i.past && !['waiting', 'approved'].includes(i.status)).slice(-6).reverse() : []), [data]);

  if (error && !data) return <ErrorBox message={error} onRetry={load} />;
  if (!data) return <Skeleton h={480} />;

  const current = open ? data.items.find((i) => i.id === open) : null;
  if (current) {
    return (
      <PostEditor key={current.id} item={current} doctor={data.doctor} canEdit={canEdit} canApprove={canApprove} toast={toast}
        onBack={() => setOpen(null)} onData={setData} />
    );
  }

  if (!data.on && data.items.length === 0) {
    return (
      <section className="crm-card">
        <Empty title="Plan Google posts">
          <span className="crm-sub" style={{ maxWidth: 560 }}>
            Two posts a week on the doctor&apos;s Google listing: Vita picks the topic from the season and the searches people make,
            writes the post and makes an info card and an 8-second animation from his words. He approves each one; it goes up at the set time.
          </span>
          {canEdit && <button type="button" className="crm-btn" disabled={busy} onClick={plan}><CalendarDays size={16} aria-hidden /> Plan the next 4 weeks</button>}
        </Empty>
      </section>
    );
  }

  const next = data.items.find((i) => i.day >= today && ['waiting', 'approved', 'planned', 'sent_back'].includes(i.status));
  const waiting = data.items.filter((i) => i.status === 'waiting' || i.status === 'sent_back');

  return (
    <div className="gp-wrap">
      <div className="gp-stats">
        <div className="crm-card gp-stat">
          <span className="crm-sub">Rhythm</span>
          <strong>{data.days.length} a week</strong>
          <span className="crm-sub">{data.days.map((d) => SHORT[d]).join(' and ')} at {data.time}{canEdit && <> · <button type="button" className="gp-link" onClick={() => setRhythm(true)}>Change</button></>}</span>
        </div>
        <div className="crm-card gp-stat">
          <span className="crm-sub">Next post</span>
          <strong>{next ? dayLabel(next.day, next.time) : 'None planned'}</strong>
          {next && <span className="crm-sub">{STATUS[next.status]?.l}</span>}
        </div>
        <div className="crm-card gp-stat">
          <span className="crm-sub">Waiting for approval</span>
          <strong>{data.counts.waiting}</strong>
          <span className="crm-sub">{canApprove ? 'Open one to approve it' : 'Dr Noori approves these'}</span>
        </div>
        <div className="crm-card gp-stat">
          <span className="crm-sub">On Google</span>
          <strong>{data.counts.live}</strong>
          <span className="crm-sub">Posts published from here</span>
        </div>
      </div>

      {canApprove && waiting.length > 0 && (
        <section className="crm-card gp-section">
          <h2 className="crm-h2">Waiting for your approval</h2>
          <div className="gp-grid">
            {waiting.map((i) => <PostRow key={i.id} item={i} onOpen={() => setOpen(i.id)} />)}
          </div>
        </section>
      )}

      <section className="crm-card gp-section">
        <div className="gp-head">
          <h2 className="crm-h2">Coming up</h2>
          {canEdit && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={plan}><CalendarDays size={15} aria-hidden /> Plan next 4 weeks</button>}
        </div>
        {groups.length === 0 && <span className="crm-sub">Nothing planned. Press Plan next 4 weeks.</span>}
        {groups.map((g) => (
          <div key={g.label} className="gp-week">
            <div className="gp-week-label">{g.label}</div>
            <div className="gp-grid">{g.items.map((i) => <PostRow key={i.id} item={i} onOpen={() => setOpen(i.id)} />)}</div>
          </div>
        ))}
      </section>

      {earlier.length > 0 && (
        <section className="crm-card gp-section">
          <h2 className="crm-h2">Earlier</h2>
          <div className="gp-grid">{earlier.map((i) => <PostRow key={i.id} item={i} onOpen={() => setOpen(i.id)} />)}</div>
        </section>
      )}

      <section className="crm-card gp-section">
        <h2 className="crm-h2">Checked on every post</h2>
        <ul className="gp-checks">
          <li>NMC guidelines: education only; no &quot;best&quot;, no promises, no patient stories, no doctor photo</li>
          <li>No phone number in the text (Google refuses it); the Learn more button opens the matching website page</li>
          <li>One search phrase, used naturally; his name and qualification on the card</li>
        </ul>
      </section>

      {rhythm && <RhythmModal data={data} onClose={() => setRhythm(false)} onData={setData} toast={toast} />}
    </div>
  );
}

function PostRow({ item, onOpen }: { item: Item; onOpen: () => void }) {
  const st = STATUS[item.status] ?? STATUS.planned;
  return (
    <button type="button" className="gp-row" onClick={onOpen}>
      {/* eslint-disable-next-line @next/next/no-img-element -- a card stored by NexMarket, already small */}
      {item.picture ? <img src={item.picture} alt="" className="gp-thumb" /> : <span className={`gp-thumb is-${item.style === 'blue' ? 'blue' : 'light'}`} aria-hidden>{item.title.slice(0, 18)}</span>}
      <span className="gp-row-body">
        <span className="crm-sub">{dayLabel(item.day, item.time)}</span>
        <strong className="gp-row-title">{item.title || item.topic}</strong>
        <span className="gp-row-tags">
          <span className="gp-tag">{item.search}</span>
          <Pill tone={st.tone}>{st.l}</Pill>
          {item.animation && <span className="gp-tag"><Film size={12} aria-hidden /> 8 s</span>}
        </span>
      </span>
    </button>
  );
}

function RhythmModal({ data, onClose, onData, toast }: { data: Res; onClose: () => void; onData: (r: Res) => void; toast: (m: string) => void }) {
  const [days, setDays] = useState<number[]>(data.days);
  const [time, setTime] = useState(data.time);
  const [busy, setBusy] = useState(false);
  const save = async () => {
    setBusy(true);
    try { onData(await crm.put<Res>('/api/v1/google/posts/settings', { days, time })); toast('Saved. New plans follow these days.'); onClose(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <Modal title="When posts go out" onClose={onClose} actions={<>
      <button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button>
      <button type="button" className="crm-btn" disabled={busy || days.length === 0} onClick={save}>Save</button>
    </>}>
      <fieldset className="gp-days">
        <legend className="crm-sub">Days (one to four a week)</legend>
        {DAY.map((d, i) => (
          <label key={d} className="gp-day">
            <input type="checkbox" checked={days.includes(i)} onChange={(e) => setDays((x) => e.target.checked ? [...x, i].sort() : x.filter((y) => y !== i))} /> {d}
          </label>
        ))}
      </fieldset>
      <label className="crm-field">Time (India)
        <input className="crm-input" type="time" value={time} onChange={(e) => setTime(e.target.value)} />
      </label>
      <span className="crm-sub">Posts already planned keep their day; change one in its own page.</span>
    </Modal>
  );
}

function PostEditor({ item, doctor, canEdit, canApprove, toast, onBack, onData }: {
  item: Item; doctor: { name: string; title: string }; canEdit: boolean; canApprove: boolean; toast: (m: string) => void;
  onBack: () => void; onData: (r: Res) => void;
}) {
  const [f, setF] = useState({
    day: item.day, time: item.time, topic: item.topic, search: item.search, lang: item.lang, pagePath: item.pagePath ?? '',
    title: item.title, p1: item.points[0] ?? '', p2: item.points[1] ?? '', p3: item.points[2] ?? '', style: item.style, text: item.text,
  });
  const [dirty, setDirty] = useState(false);
  const [artChanged, setArtChanged] = useState(false);
  const [busy, setBusy] = useState<string | null>(null);
  const [progress, setProgress] = useState(0);
  const [note, setNote] = useState('');
  const [backOpen, setBackOpen] = useState(false);
  const cardRef = useRef<HTMLCanvasElement>(null);
  const animRef = useRef<HTMLCanvasElement>(null);
  const playing = useRef<number | null>(null);

  const editable = canEdit && ['planned', 'waiting', 'sent_back', 'failed'].includes(item.status);
  const art: PostArt = useMemo(() => ({
    title: f.title || f.topic, points: [f.p1, f.p2, f.p3].filter((x) => x.trim()), lang: f.lang, style: f.style,
    doctorName: doctor.name, doctorTitle: doctor.title.split(',')[0] || doctor.title,
  }), [f, doctor]);

  useEffect(() => {
    let live = true;
    void ensureFonts().then(() => { if (live && cardRef.current) drawCard(cardRef.current, art); });
    if (cardRef.current) drawCard(cardRef.current, art);
    return () => { live = false; };
  }, [art]);
  useEffect(() => () => { if (playing.current) cancelAnimationFrame(playing.current); }, []);

  const set = (k: keyof typeof f, v: string) => {
    setF((x) => ({ ...x, [k]: v }));
    setDirty(true);
    if (['title', 'p1', 'p2', 'p3', 'style', 'lang', 'topic'].includes(k)) setArtChanged(true);
  };

  const save = async (quiet = false): Promise<Res | null> => {
    try {
      const r = await crm.put<Res>(`/api/v1/google/posts/${item.id}`, {
        day: f.day, time: f.time, topic: f.topic, search: f.search, lang: f.lang, pagePath: f.pagePath, title: f.title,
        points: [f.p1, f.p2, f.p3], style: f.style, text: f.text,
      });
      onData(r); setDirty(false);
      if (!quiet) toast('Saved.');
      return r;
    } catch (e) { toast(friendlyError(e)); return null; }
  };

  const draft = async () => {
    setBusy('draft');
    try {
      const r = await crm.post<Res>(`/api/v1/google/posts/${item.id}/draft`, {});
      onData(r);
      const n = r.items.find((x) => x.id === item.id);
      if (n) {
        setF((x) => ({ ...x, title: n.title, p1: n.points[0] ?? '', p2: n.points[1] ?? '', p3: n.points[2] ?? '', text: n.text }));
        setArtChanged(true); setDirty(false);
      }
      toast('Vita wrote it. Read it over before it goes for approval.');
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  /** Makes the card (always) and the animation (when it is missing or the words changed), and uploads them. */
  const makeArt = async (withVideo: boolean): Promise<boolean> => {
    await ensureFonts();
    setBusy('card');
    try {
      const png = await cardBlob(art);
      const fd = new FormData(); fd.append('file', png, 'google-post.png');
      let r = await crm.upload<Res>(`/api/v1/google/posts/${item.id}/card`, fd);
      onData(r);
      if (withVideo && recordType()) {
        setBusy('video'); setProgress(0);
        const v = await recordAnimation(art, setProgress);
        if (v && v.size > 0) {
          const vd = new FormData(); vd.append('file', v, v.type === 'video/mp4' ? 'google-post.mp4' : 'google-post.webm');
          r = await crm.upload<Res>(`/api/v1/google/posts/${item.id}/animation`, vd);
          onData(r);
        }
      }
      setArtChanged(false);
      return true;
    } catch (e) { toast(friendlyError(e)); return false; } finally { setBusy(null); }
  };

  const approve = async () => {
    if (dirty && !(await save(true))) return;
    if (!(await makeArt(artChanged || !item.animation))) return;
    setBusy('approve');
    try {
      onData(await crm.post<Res>(`/api/v1/google/posts/${item.id}/approve`, {}));
      toast(`Approved. It goes up on Google ${dayLabel(f.day, f.time)}.`);
      onBack();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const act = async (path: string, body: unknown, msg: string, back = false) => {
    setBusy(path);
    try { onData(await crm.post<Res>(`/api/v1/google/posts/${item.id}/${path}`, body)); toast(msg); if (back) onBack(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const play = () => {
    const c = animRef.current;
    if (!c) return;
    if (playing.current) cancelAnimationFrame(playing.current);
    c.width = 1080; c.height = 1920;
    const ctx = c.getContext('2d')!;
    const start = performance.now();
    const tick = () => {
      const t = (performance.now() - start) / 1000;
      drawFrame(ctx, Math.min(t, 8), art);
      playing.current = t < 8 ? requestAnimationFrame(tick) : null;
    };
    void ensureFonts().then(() => { playing.current = requestAnimationFrame(tick); });
  };

  const st = STATUS[item.status] ?? STATUS.planned;
  const len = f.text.length;
  const canApproveNow = canApprove && ['waiting', 'sent_back', 'failed'].includes(item.status) && f.text.trim().length > 0;

  return (
    <div className="gp-wrap">
      <div className="gp-head">
        <button type="button" className="crm-btn is-ghost is-sm" onClick={onBack}><ChevronLeft size={16} aria-hidden /> Posts</button>
        <Pill tone={st.tone}>{st.l}</Pill>
      </div>
      <h2 className="crm-h1 gp-title">{dayLabel(f.day, f.time)} · {f.title || f.topic}</h2>
      {item.note && <div className="crm-error" role="status">Sent back: {item.note}</div>}
      {item.error && <div className="crm-error" role="status">{item.error}</div>}
      {item.animStatus === 'failed' && <div className="crm-error" role="status">The animation didn&apos;t reach Google: {item.animError}</div>}

      <div className="gp-editor">
        <div className="gp-col">
          <section className="crm-card gp-section">
            <div className="gp-two">
              <label className="crm-field">Day<input className="crm-input" type="date" value={f.day} disabled={!editable} onChange={(e) => set('day', e.target.value)} /></label>
              <label className="crm-field">Time (India)<input className="crm-input" type="time" value={f.time} disabled={!editable} onChange={(e) => set('time', e.target.value)} /></label>
            </div>
            <label className="crm-field">Topic<input className="crm-input" value={f.topic} disabled={!editable} onChange={(e) => set('topic', e.target.value)} /></label>
            <div className="gp-two">
              <label className="crm-field">Search it answers<input className="crm-input" value={f.search} disabled={!editable} onChange={(e) => set('search', e.target.value)} /></label>
              <label className="crm-field">Learn more opens<input className="crm-input" value={f.pagePath} placeholder="/services/…" disabled={!editable} onChange={(e) => set('pagePath', e.target.value)} /></label>
            </div>
            <div className="gp-two">
              <label className="crm-field">Language
                <select className="crm-select" value={f.lang} disabled={!editable} onChange={(e) => set('lang', e.target.value)}>
                  {LANGS.map((l) => <option key={l.k} value={l.k}>{l.l}</option>)}
                </select>
              </label>
              <label className="crm-field">Card colours
                <select className="crm-select" value={f.style} disabled={!editable} onChange={(e) => set('style', e.target.value)}>
                  <option value="light">Light</option><option value="blue">Deep blue</option>
                </select>
              </label>
            </div>
          </section>

          <section className="crm-card gp-section">
            <div className="gp-head">
              <h3 className="crm-h2">Words</h3>
              {editable && <button type="button" className="crm-btn is-secondary is-sm" disabled={!!busy} onClick={draft}><Sparkles size={15} aria-hidden /> {busy === 'draft' ? 'Vita is writing…' : item.text ? 'Write again with Vita' : 'Write with Vita'}</button>}
            </div>
            <label className="crm-field">Card headline<input className="crm-input gp-hi" value={f.title} maxLength={80} disabled={!editable} onChange={(e) => set('title', e.target.value)} /></label>
            {(['p1', 'p2', 'p3'] as const).map((k, i) => (
              <label key={k} className="crm-field">Point {i + 1}<input className="crm-input gp-hi" value={f[k]} maxLength={60} disabled={!editable} onChange={(e) => set(k, e.target.value)} /></label>
            ))}
            <label className="crm-field">Post text
              <textarea className="crm-textarea gp-hi" rows={8} value={f.text} maxLength={1500} disabled={!editable} onChange={(e) => set('text', e.target.value)} />
              <span className={`crm-sub ${len > 1500 ? 'gp-over' : ''}`}>{len.toLocaleString('en-IN')} of 1,500 characters · Google shows about the first 100 in the listing, so the point comes first</span>
            </label>
          </section>

          <div className="gp-actions">
            {editable && <button type="button" className="crm-btn is-secondary" disabled={!dirty || !!busy} onClick={() => void save()}>Save</button>}
            {editable && <button type="button" className="crm-btn is-secondary" disabled={!!busy || !f.text.trim()} onClick={() => void makeArt(true)}>
              <ImageIcon size={16} aria-hidden /> {busy === 'card' ? 'Making the card…' : busy === 'video' ? `Recording the animation… ${Math.round(progress * 100)}%` : 'Make card and animation'}
            </button>}
            {canApproveNow && <button type="button" className="crm-btn" disabled={!!busy} onClick={approve}><Check size={16} aria-hidden /> {busy === 'approve' ? 'Approving…' : busy === 'video' ? `Recording… ${Math.round(progress * 100)}%` : 'Approve'}</button>}
            {canApprove && item.status === 'waiting' && <button type="button" className="crm-btn is-secondary" disabled={!!busy} onClick={() => setBackOpen(true)}><Send size={16} aria-hidden /> Send back</button>}
            {canEdit && item.status === 'approved' && <button type="button" className="crm-btn is-secondary" disabled={!!busy} onClick={() => void act('reopen', {}, 'Taken back. Change it, then approve it again.')}><RotateCcw size={16} aria-hidden /> Change</button>}
            {canEdit && item.status === 'skipped' && <button type="button" className="crm-btn is-secondary" disabled={!!busy} onClick={() => void act('reopen', {}, 'Back in the plan.')}><RotateCcw size={16} aria-hidden /> Bring back</button>}
            {canEdit && !['live', 'skipped'].includes(item.status) && <button type="button" className="crm-btn is-ghost" disabled={!!busy} onClick={() => void act('skip', {}, 'Skipped. Nothing goes out that day.', true)}><SkipForward size={16} aria-hidden /> Skip this day</button>}
          </div>
          {busy === 'video' && <span className="crm-sub">Keep this tab open: the animation is recorded in real time (8 seconds).</span>}
        </div>

        <div className="gp-col gp-preview">
          <span className="crm-sub">The card on Google</span>
          <canvas ref={cardRef} className="gp-card" role="img" aria-label={`Card: ${art.title}`} />
          <span className="crm-sub">The 8-second animation (profile videos, Reels, Shorts)</span>
          <div className="gp-anim-row">
            <canvas ref={animRef} className="gp-anim" width={1080} height={1920} role="img" aria-label="Animation preview" />
            <div className="gp-anim-side">
              <button type="button" className="crm-btn is-secondary is-sm" onClick={play}><Play size={15} aria-hidden /> Play preview</button>
              {item.animation && <a className="crm-btn is-ghost is-sm" href={item.animation} target="_blank" rel="noreferrer"><Film size={15} aria-hidden /> Download {item.animType === 'video/mp4' ? 'MP4' : 'WebM'}</a>}
              {!recordType() && <span className="crm-sub">This browser can&apos;t record video; the post goes out with the card only.</span>}
              {item.animType === 'video/webm' && <span className="crm-sub">This browser made WebM, which Google doesn&apos;t take; make it again in Chrome or Safari for MP4.</span>}
              {item.animStatus === 'uploaded' && <span className="crm-sub">Added to the profile&apos;s photos and videos.</span>}
            </div>
          </div>
        </div>
      </div>

      {backOpen && (
        <Modal title="Send back to the team" onClose={() => setBackOpen(false)} actions={<>
          <button type="button" className="crm-btn is-secondary" onClick={() => setBackOpen(false)}>Cancel</button>
          <button type="button" className="crm-btn" disabled={!!busy} onClick={() => { setBackOpen(false); void act('send-back', { note }, 'Sent back with your note.', true); }}>Send back</button>
        </>}>
          <label className="crm-field">What should change?
            <textarea className="crm-textarea" rows={3} value={note} onChange={(e) => setNote(e.target.value)} />
          </label>
        </Modal>
      )}
    </div>
  );
}
