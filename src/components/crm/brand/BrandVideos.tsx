'use client';

import { useEffect, useMemo, useRef, useState } from 'react';
import { ArrowLeft, CalendarClock, Check, Clapperboard, Film, ImagePlus, Music, RotateCcw, Send, Trash2, Undo2, Upload, Wand2 } from 'lucide-react';
import { API_ORIGIN, crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Pill, Skeleton, friendlyError, useLoader } from '@/components/crm/ui';
import type { Tone } from '@/components/crm/ui';

interface Summary {
  id: string; title: string; lang: string; kind: string; status: string; scriptId?: string | null; sourceName: string; sourceBytes: number;
  seconds: number; width: number; height: number; hasTranscript: boolean; hasPlan: boolean; planVersion: number; latestVersion: number;
  poster?: string | null; openFeedback: number; approvedVersion?: number | null; approvedBy?: string | null; approvedAt?: string | null;
  scheduledAt?: string | null; platforms?: string | null; note?: string | null; error?: string | null; createdByName?: string | null; createdAt: string; updatedAt: string;
}
interface ListRes { videos: Summary[]; waiting: number; canEdit: boolean; canApprove: boolean; chunkBytes: number; maxBytes: number }
interface Line { from: number; to: number; text: string }
interface Plan {
  keep: { from: number; to: number }[];
  captions: { on: boolean; style: string; position: string; maxWords: number; lines: Line[]; fix: Record<string, string> };
  hook?: { text: string; seconds: number } | null;
  nameStrip?: { name: string; title: string; at: number; seconds: number } | null;
  ending?: { lines: string[]; seconds: number } | null;
  logo: boolean; music?: { key?: string | null; volume: number } | null; shapes: string[]; fit: Record<string, string>;
  focusX: number; focusY: number; cleanVoice: boolean; notes?: string | null;
}
interface Version { n: number; planVersion: number; shape: string; label: string; seconds: number; bytes: number; width: number; height: number; at: string; url: string; poster?: string | null }
interface Feedback { by: string; byName?: string | null; at: string; text: string; version?: number | null; done: boolean }
interface PostText { platform: string; title?: string | null; text?: string | null; tags?: string[] | null }
interface Detail {
  video: Summary; sentences: Line[]; text?: string | null; plan?: Plan | null; finishedSeconds?: number | null; captions?: Line[] | null;
  versions: Version[]; feedback: Feedback[]; texts: PostText[]; posted?: unknown; canApprove: boolean; canEdit: boolean;
}
interface MusicItem { key: string; name: string; mood?: string | null; licence?: string | null }
interface Assets { logo: boolean; music: MusicItem[] }

const STATUS: Record<string, { l: string; tone: Tone }> = {
  uploading: { l: 'Uploading', tone: 'neutral' }, uploaded: { l: 'Uploaded', tone: 'neutral' }, transcribing: { l: 'Writing out the words', tone: 'info' },
  ready: { l: 'Ready to edit', tone: 'info' }, rendering: { l: 'Making a version', tone: 'info' }, review: { l: 'Version ready to check', tone: 'warn' },
  waiting: { l: 'Waiting for the doctor', tone: 'warn' }, sent_back: { l: 'Sent back', tone: 'bad' }, approved: { l: 'Approved', tone: 'ok' },
  scheduled: { l: 'Scheduled', tone: 'info' }, posted: { l: 'Posted', tone: 'ok' }, failed: { l: 'Something failed', tone: 'bad' },
};
const BUSY = new Set(['uploading', 'uploaded', 'transcribing', 'rendering']);
const LANGS = [{ k: 'hi', l: 'हिन्दी' }, { k: 'hinglish', l: 'Hinglish' }, { k: 'bn', l: 'বাংলা' }, { k: 'ur', l: 'اردو' }, { k: 'en', l: 'English' }];
const PLATFORMS = [
  { k: 'youtube_short', l: 'YouTube Shorts', shape: '9x16' }, { k: 'instagram', l: 'Instagram Reels', shape: '9x16' },
  { k: 'facebook', l: 'Facebook', shape: '9x16' }, { k: 'youtube', l: 'YouTube (wide)', shape: '16x9' },
];
const SHAPES = [{ k: '9x16', l: 'Tall (Reels, Shorts)' }, { k: '16x9', l: 'Wide (YouTube)' }, { k: '1x1', l: 'Square' }, { k: '4x5', l: 'Portrait feed' }];
const CAPTION_STYLES = [{ k: 'bold', l: 'Bold white' }, { k: 'box', l: 'White on a dark box' }, { k: 'yellow', l: 'Yellow' }];

const fileUrl = (p?: string | null) => (p ? `${API_ORIGIN}${p}` : undefined);
const mmss = (s: number) => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`;
const mb = (b: number) => `${(b / 1048576).toFixed(b > 100 * 1048576 ? 0 : 1)} MB`;
const when = (iso?: string | null) => (iso ? new Date(iso).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' }) : '');

/**
 * Videos: the doctor's clip goes up as it was shot. Claude (through the connector) or the team cuts the pauses and slips, adds
 * captions in his own words, the hook, his name and the closing card, and makes each shape. He approves one version; it goes
 * out on the day picked.
 */
export function BrandVideos({ toast }: { toast: (m: string) => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<ListRes>('/api/v1/brand/videos'), []);
  const [open, setOpen] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);
  const [showAssets, setShowAssets] = useState(false);

  const busy = data?.videos.some((v) => BUSY.has(v.status) && v.status !== 'uploading');
  useEffect(() => {
    if (!busy || open) return;
    const t = setInterval(() => void reload(), 10000);
    return () => clearInterval(t);
  }, [busy, open, reload]);

  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={480} />;
  if (!data) return null;
  if (open) return <VideoDetail id={open} toast={toast} onBack={() => { setOpen(null); void reload(); }} />;

  const n = (s: string[]) => data.videos.filter((v) => s.includes(v.status)).length;
  return (
    <div className="bs-stack">
      <section className="crm-kpis">
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Being edited</span><span className="crm-kpi-value">{n(['uploaded', 'transcribing', 'ready', 'rendering', 'review', 'sent_back'])}</span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Waiting for him</span><span className="crm-kpi-value">{data.waiting}</span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Approved or scheduled</span><span className="crm-kpi-value">{n(['approved', 'scheduled'])}</span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Posted</span><span className="crm-kpi-value">{n(['posted'])}</span></div>
      </section>
      <div className="crm-card-head">
        <h2 className="crm-h" style={{ margin: 0 }}>Videos</h2>
        <span style={{ flex: 1 }} />
        {data.canEdit && <button type="button" className="crm-btn is-sm is-ghost" onClick={() => setShowAssets((x) => !x)}><Music size={15} aria-hidden /> Logo and music</button>}
        {data.canEdit && <button type="button" className="crm-btn is-sm" onClick={() => setAdding(true)}><Upload size={15} aria-hidden /> Upload a clip</button>}
      </div>
      {showAssets && <AssetsPanel toast={toast} />}
      {adding && <UploadForm chunkBytes={data.chunkBytes} maxBytes={data.maxBytes} toast={toast} onCancel={() => setAdding(false)} onDone={(id) => { setAdding(false); setOpen(id); }} />}
      {data.videos.length === 0 && !adding && (
        <Empty title="No videos yet">Upload the clip as it was recorded on the phone. The words are written out, then ask Claude in plain words how to edit it: cut the pauses, add captions, make a Reel and a YouTube version.</Empty>
      )}
      <div className="bv-grid">
        {data.videos.map((v) => {
          const st = STATUS[v.status] ?? STATUS.ready;
          return (
            <button key={v.id} type="button" className="crm-card bv-tile" onClick={() => setOpen(v.id)}>
              <span className="bv-thumb">
                {v.poster ? <img src={fileUrl(v.poster)} alt="" loading="lazy" /> : <Film size={28} aria-hidden />}
                {v.seconds > 0 && <span className="bv-len">{mmss(v.seconds)}</span>}
              </span>
              <span className="bv-tile-body">
                <strong>{v.title}</strong>
                <span className="bv-row"><Pill tone={st.tone}>{st.l}</Pill>{v.openFeedback > 0 && <span className="crm-sub">{v.openFeedback} change{v.openFeedback > 1 ? 's' : ''} asked</span>}</span>
                <span className="crm-sub">{v.latestVersion > 0 ? `Version ${v.latestVersion}` : 'No version yet'} · {v.createdByName ?? ''} · {when(v.updatedAt)}</span>
                {v.status === 'scheduled' && <span className="crm-sub">Goes out {when(v.scheduledAt)}</span>}
                {v.status === 'failed' && v.error && <span className="crm-sub bs-over">{v.error}</span>}
              </span>
            </button>
          );
        })}
      </div>
    </div>
  );
}

/* ─── Upload, in 4 MB pieces so a long clip survives a weak connection ─────────────────────────── */

function UploadForm({ chunkBytes, maxBytes, toast, onCancel, onDone }: { chunkBytes: number; maxBytes: number; toast: (m: string) => void; onCancel: () => void; onDone: (id: string) => void }) {
  const [file, setFile] = useState<File | null>(null);
  const [title, setTitle] = useState('');
  const [lang, setLang] = useState('hi');
  const [progress, setProgress] = useState<number | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const stop = useRef(false);
  useEffect(() => () => { stop.current = true; }, []);

  const go = async () => {
    if (!file) return;
    if (file.size > maxBytes) { setErr(`The clip is ${mb(file.size)}. Clips can be up to ${mb(maxBytes)}.`); return; }
    setErr(null); setProgress(0);
    try {
      const made = await crm.post<{ id: string; chunkBytes: number; chunks: number }>('/api/v1/brand/videos', { title: title.trim() || file.name.replace(/\.[^.]+$/, ''), lang, fileName: file.name, bytes: file.size, kind: 'doctor' });
      const size = made.chunkBytes || chunkBytes;
      let i = 0; let tries = 0;
      while (i < made.chunks) {
        if (stop.current) return;
        try {
          const r = await crm.putRaw<{ next: number }>(`/api/v1/brand/videos/${made.id}/chunk/${i}`, file.slice(i * size, Math.min(file.size, (i + 1) * size)));
          i = r.next; tries = 0;
          setProgress(Math.round((i / made.chunks) * 100));
        } catch (e) {
          const next = /"next":\s*(\d+)/.exec(e instanceof Error ? e.message : '');
          if (next) { i = Number(next[1]); continue; }
          if (++tries > 4) throw e;
          await new Promise((r) => setTimeout(r, 1500 * tries));
        }
      }
      await crm.post(`/api/v1/brand/videos/${made.id}/finish`);
      toast('Uploaded. The words are being written out; it takes a minute or two.');
      onDone(made.id);
    } catch (e) {
      setErr(friendlyError(e)); setProgress(null);
    }
  };

  return (
    <section className="crm-card bv-upload">
      <label className="crm-field">The clip
        <input className="crm-input" type="file" accept="video/mp4,video/quicktime,video/webm,video/x-matroska,.mp4,.mov,.m4v,.webm,.mkv" disabled={progress !== null}
          onChange={(e) => { const f = e.target.files?.[0] ?? null; setFile(f); if (f && !title) setTitle(f.name.replace(/\.[^.]+$/, '')); }} />
      </label>
      {file && <span className="crm-sub">{file.name} · {mb(file.size)}</span>}
      <div className="bv-two">
        <label className="crm-field">Name it<input className="crm-input" value={title} maxLength={120} disabled={progress !== null} onChange={(e) => setTitle(e.target.value)} placeholder="Kidney stone, when to see the doctor" /></label>
        <label className="crm-field">Spoken in<select className="crm-select" value={lang} disabled={progress !== null} onChange={(e) => setLang(e.target.value)}>{LANGS.map((l) => <option key={l.k} value={l.k}>{l.l}</option>)}</select></label>
      </div>
      {progress !== null && (
        <div className="bv-progress" role="progressbar" aria-valuenow={progress} aria-valuemin={0} aria-valuemax={100}>
          <span style={{ width: `${progress}%` }} /><em>{progress}% uploaded. Keep this page open.</em>
        </div>
      )}
      {err && <div className="crm-error" role="alert">{err}</div>}
      <div className="bv-actions">
        <button type="button" className="crm-btn" disabled={!file || progress !== null} onClick={() => void go()}><Upload size={15} aria-hidden /> Upload</button>
        <button type="button" className="crm-btn is-ghost" onClick={() => { stop.current = true; onCancel(); }}>Cancel</button>
      </div>
    </section>
  );
}

/* ─── One video ───────────────────────────────────────────────────────────────────────────── */

function VideoDetail({ id, toast, onBack }: { id: string; toast: (m: string) => void; onBack: () => void }) {
  const { data, error, loading, reload, setData } = useLoader(() => crm.get<Detail>(`/api/v1/brand/videos/${id}`), [id]);
  const [busyAct, setBusyAct] = useState<string | null>(null);
  const status = data?.video.status;
  useEffect(() => {
    if (!status || !BUSY.has(status)) return;
    const t = setInterval(() => void reload(), 6000);
    return () => clearInterval(t);
  }, [status, reload]);

  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={520} />;
  if (!data) return null;
  const v = data.video;
  const st = STATUS[v.status] ?? STATUS.ready;
  const latest = data.versions.filter((x) => x.n === v.latestVersion);
  const older = [...new Set(data.versions.filter((x) => x.n !== v.latestVersion).map((x) => x.n))];
  const locked = ['waiting', 'approved', 'scheduled', 'posted'].includes(v.status);

  const act = async (key: string, fn: () => Promise<unknown>, ok: string) => {
    setBusyAct(key);
    try { await fn(); toast(ok); await reload(); } catch (e) { toast(friendlyError(e)); } finally { setBusyAct(null); }
  };

  return (
    <div className="bs-stack">
      <div className="crm-card-head">
        <button type="button" className="crm-btn is-sm is-ghost" onClick={onBack}><ArrowLeft size={15} aria-hidden /> All videos</button>
        <h2 className="crm-h" style={{ margin: 0 }}>{v.title}</h2>
        <Pill tone={st.tone}>{st.l}</Pill>
        <span style={{ flex: 1 }} />
        {data.canEdit && !locked && (
          <button type="button" className="crm-btn is-sm is-ghost" disabled={busyAct !== null} onClick={() => { if (window.confirm('Delete this video and every version of it?')) void act('del', () => crm.del(`/api/v1/brand/videos/${id}`), 'Deleted.').then(onBack); }}>
            <Trash2 size={15} aria-hidden /> Delete
          </button>
        )}
      </div>

      {BUSY.has(v.status) && (
        <div className="crm-card bv-note">
          <Clapperboard size={18} aria-hidden />
          <span>{v.status === 'rendering' ? 'Making the new version. A one-minute clip takes about a minute for each shape.' : v.status === 'uploading' ? 'The upload did not finish. Upload the clip again.' : 'Writing out what he says, word by word, so the pauses and slips can be cut. About a minute.'}</span>
        </div>
      )}
      {v.status === 'failed' && <div className="crm-error" role="alert">{v.error ?? 'Something failed.'} {data.canEdit && <button type="button" className="crm-btn is-sm" onClick={() => void act('render', () => crm.post(`/api/v1/brand/videos/${id}/render`), 'Trying again.')}>Try again</button>}</div>}
      {v.status === 'sent_back' && v.note && <div className="crm-card bv-note is-bad"><Undo2 size={18} aria-hidden /><span><strong>He sent it back:</strong> {v.note}</span></div>}

      {/* The versions */}
      <section className="crm-card">
        <div className="crm-card-head"><h3 className="crm-h" style={{ margin: 0 }}>{v.latestVersion > 0 ? `Version ${v.latestVersion}` : 'The clip'}</h3>
          {data.finishedSeconds != null && <span className="crm-sub">{mmss(data.finishedSeconds)} after the cuts, from {mmss(v.seconds)}</span>}
          {v.approvedVersion && <Pill tone="ok">Version {v.approvedVersion} approved by {v.approvedBy}</Pill>}
        </div>
        {latest.length === 0 && <p className="crm-sub">No version yet. Ask Claude how to edit it, or use the quick changes below and press Make a version.</p>}
        <div className="bv-players">
          {latest.map((x) => (
            <figure key={x.shape} className={`bv-player is-${x.shape}`}>
              <video src={fileUrl(x.url)} poster={fileUrl(x.poster)} controls preload="metadata" playsInline />
              <figcaption className="crm-sub">{x.label} · {x.width}×{x.height} · {mmss(x.seconds)} · {mb(x.bytes)} · <a href={fileUrl(x.url)} download>Download</a></figcaption>
            </figure>
          ))}
        </div>
        {older.length > 0 && (
          <details className="bv-older"><summary className="crm-sub">Earlier versions ({older.length})</summary>
            {older.map((n) => (
              <div key={n} className="bv-older-row"><strong>Version {n}</strong>
                {data.versions.filter((x) => x.n === n).map((x) => <a key={x.shape} href={fileUrl(x.url)} target="_blank" rel="noreferrer">{x.label}</a>)}
                <span className="crm-sub">{when(data.versions.find((x) => x.n === n)?.at)}</span>
              </div>
            ))}
          </details>
        )}
      </section>

      <Changes id={id} data={data} toast={toast} onSaved={reload} />
      {data.canEdit && data.plan && !locked && <QuickEdit id={id} data={data} toast={toast} onSaved={reload} />}
      {data.sentences.length > 0 && <Words data={data} />}
      {data.canEdit && v.latestVersion > 0 && <PostTexts id={id} data={data} locked={['scheduled', 'posted'].includes(v.status)} toast={toast} onSaved={(texts) => setData({ ...data, texts })} />}

      {/* Approval and posting */}
      <section className="crm-card">
        <h3 className="crm-h">Approval and posting</h3>
        <div className="bv-actions">
          {data.canEdit && (v.status === 'review' || v.status === 'sent_back') && (
            <button type="button" className="crm-btn" disabled={busyAct !== null} onClick={() => void act('submit', () => crm.post(`/api/v1/brand/videos/${id}/submit`, { version: v.latestVersion }), 'Sent to the doctor.')}>
              <Send size={15} aria-hidden /> Send version {v.latestVersion} to the doctor
            </button>
          )}
          {data.canApprove && v.status === 'waiting' && <ApproveBox id={id} toast={toast} onDone={reload} />}
          {data.canEdit && ['waiting', 'approved', 'scheduled'].includes(v.status) && (
            <button type="button" className="crm-btn is-ghost" disabled={busyAct !== null} onClick={() => void act('reopen', () => crm.post(`/api/v1/brand/videos/${id}/reopen`), 'Taken back for changes.')}>
              <RotateCcw size={15} aria-hidden /> Take it back for changes
            </button>
          )}
        </div>
        {v.status === 'waiting' && !data.canApprove && <p className="crm-sub">With the doctor. He sees it in Brand Studio and gets a notification.</p>}
        {data.canEdit && (v.status === 'approved' || v.status === 'scheduled') && <ScheduleBox id={id} v={v} versions={data.versions.filter((x) => x.n === v.approvedVersion)} toast={toast} onDone={reload} />}
        {v.status === 'posted' && <p className="crm-sub">Posted on {v.platforms?.split(',').map((p) => PLATFORMS.find((x) => x.k === p)?.l ?? p).join(', ')}.</p>}
      </section>
    </div>
  );
}

function Changes({ id, data, toast, onSaved }: { id: string; data: Detail; toast: (m: string) => void; onSaved: () => void }) {
  const [text, setText] = useState('');
  const [saving, setSaving] = useState(false);
  const save = async () => {
    setSaving(true);
    try { await crm.post(`/api/v1/brand/videos/${id}/feedback`, { text, version: data.video.latestVersion || null }); setText(''); toast('Noted. Ask Claude to make the change, or make it below.'); onSaved(); }
    catch (e) { toast(friendlyError(e)); } finally { setSaving(false); }
  };
  return (
    <section className="crm-card">
      <h3 className="crm-h"><Wand2 size={16} aria-hidden /> What to change</h3>
      <p className="crm-sub">Write it the way you would say it: “cut the cough at 0:42”, “captions a little bigger”, “start from where he says पथरी”. Claude reads these through the connector, makes the change and a new version.</p>
      <textarea className="crm-textarea" rows={3} value={text} maxLength={1500} onChange={(e) => setText(e.target.value)} />
      <div className="bv-actions"><button type="button" className="crm-btn is-sm" disabled={saving || !text.trim()} onClick={() => void save()}>Add</button></div>
      {data.feedback.length > 0 && (
        <ul className="bv-feedback">
          {[...data.feedback].reverse().map((f, i) => (
            <li key={i} className={f.done ? 'is-done' : ''}>
              {f.done ? <Check size={14} aria-hidden /> : <span className="bv-dot" aria-hidden />}
              <span><strong>{f.byName ?? 'Someone'}</strong>{f.version ? ` on version ${f.version}` : ''}: {f.text} <span className="crm-sub">{when(f.at)}{f.done ? ' · done' : ''}</span></span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/** The few changes people make most, without Claude: the shapes, the caption look, the hook line, the music, the logo. */
function QuickEdit({ id, data, toast, onSaved }: { id: string; data: Detail; toast: (m: string) => void; onSaved: () => void }) {
  const [plan, setPlan] = useState<Plan>(() => JSON.parse(JSON.stringify(data.plan)) as Plan);
  const [music, setMusic] = useState<MusicItem[]>([]);
  const [saving, setSaving] = useState(false);
  useEffect(() => { crm.get<Assets>('/api/v1/brand/videos/assets').then((a) => setMusic(a.music)).catch(() => undefined); }, []);
  const set = (p: Partial<Plan>) => setPlan((x) => ({ ...x, ...p }));
  const save = async (render: boolean) => {
    setSaving(true);
    try {
      const r = await crm.put<{ flags: { text: string; why: string }[] }>(`/api/v1/brand/videos/${id}/plan`, { plan, render });
      toast(r.flags.length ? `Saved. Check the wording: ${r.flags.map((f) => f.why).join(' ')}` : render ? 'Saved. Making the new version.' : 'Saved.');
      onSaved();
    } catch (e) { toast(friendlyError(e)); } finally { setSaving(false); }
  };
  const toggleShape = (k: string) => set({ shapes: plan.shapes.includes(k) ? plan.shapes.filter((s) => s !== k) : [...plan.shapes, k] });
  return (
    <section className="crm-card">
      <h3 className="crm-h">Quick changes</h3>
      <div className="bv-quick">
        <fieldset className="crm-field"><legend>Shapes</legend>
          <span className="bv-checks">{SHAPES.map((s) => <label key={s.k}><input type="checkbox" checked={plan.shapes.includes(s.k)} onChange={() => toggleShape(s.k)} /> {s.l}</label>)}</span>
        </fieldset>
        <label className="crm-field">Captions
          <select className="crm-select" value={plan.captions.on ? plan.captions.style : 'off'} onChange={(e) => set({ captions: { ...plan.captions, on: e.target.value !== 'off', style: e.target.value === 'off' ? plan.captions.style : e.target.value } })}>
            {CAPTION_STYLES.map((c) => <option key={c.k} value={c.k}>{c.l}</option>)}<option value="off">No captions</option>
          </select>
        </label>
        <label className="crm-field">Caption place
          <select className="crm-select" value={plan.captions.position} onChange={(e) => set({ captions: { ...plan.captions, position: e.target.value } })}>
            <option value="bottom">Low</option><option value="middle">Middle</option><option value="top">High</option>
          </select>
        </label>
        <label className="crm-field">Opening line on screen
          <input className="crm-input" value={plan.hook?.text ?? ''} maxLength={80} onChange={(e) => set({ hook: e.target.value ? { text: e.target.value, seconds: plan.hook?.seconds ?? 3 } : null })} />
        </label>
        <label className="crm-field">Music
          <select className="crm-select" value={plan.music?.key ?? ''} onChange={(e) => set({ music: e.target.value ? { key: e.target.value, volume: plan.music?.volume ?? 0.1 } : null })}>
            <option value="">No music</option>{music.map((m) => <option key={m.key} value={m.key}>{m.name}{m.mood ? ` (${m.mood})` : ''}</option>)}
          </select>
        </label>
        <span className="bv-checks">
          <label><input type="checkbox" checked={plan.logo} onChange={(e) => set({ logo: e.target.checked })} /> Hospital logo</label>
          <label><input type="checkbox" checked={plan.cleanVoice} onChange={(e) => set({ cleanVoice: e.target.checked })} /> Clean up the voice</label>
        </span>
      </div>
      <div className="bv-actions">
        <button type="button" className="crm-btn" disabled={saving || plan.shapes.length === 0} onClick={() => void save(true)}><Clapperboard size={15} aria-hidden /> Save and make a version</button>
        <button type="button" className="crm-btn is-ghost" disabled={saving} onClick={() => void save(false)}>Save only</button>
      </div>
    </section>
  );
}

/** What he says, line by line; the lines cut from the edit are struck through. */
function Words({ data }: { data: Detail }) {
  const keep = data.plan?.keep ?? [];
  const kept = (l: Line) => keep.length === 0 || keep.some((k) => l.from >= k.from - 0.2 && l.to <= k.to + 0.2);
  return (
    <section className="crm-card">
      <details>
        <summary className="crm-h" style={{ cursor: 'pointer' }}>What he says ({data.sentences.length} lines)</summary>
        <ol className="bv-lines">
          {data.sentences.map((l, i) => (
            <li key={i} className={kept(l) ? '' : 'is-cut'}><span className="crm-sub">{mmss(l.from)}</span> {l.text}</li>
          ))}
        </ol>
      </details>
    </section>
  );
}

function PostTexts({ id, data, locked, toast, onSaved }: { id: string; data: Detail; locked: boolean; toast: (m: string) => void; onSaved: (t: PostText[]) => void }) {
  const initial = useMemo(() => PLATFORMS.map((p) => data.texts.find((t) => t.platform === p.k) ?? { platform: p.k, title: '', text: '', tags: [] }), [data.texts]);
  const [texts, setTexts] = useState<PostText[]>(initial);
  const [saving, setSaving] = useState(false);
  const upd = (i: number, p: Partial<PostText>) => setTexts((xs) => xs.map((x, j) => (j === i ? { ...x, ...p } : x)));
  const save = async () => {
    setSaving(true);
    try {
      const body = texts.filter((t) => (t.text ?? '').trim() || (t.title ?? '').trim());
      const r = await crm.put<{ texts: PostText[]; flags: { why: string }[] }>(`/api/v1/brand/videos/${id}/texts`, { texts: body });
      toast(r.flags.length ? `Saved. Check the wording: ${r.flags.map((f) => f.why).join(' ')}` : 'Saved.');
      onSaved(r.texts);
    } catch (e) { toast(friendlyError(e)); } finally { setSaving(false); }
  };
  return (
    <section className="crm-card">
      <h3 className="crm-h">Posting text</h3>
      <p className="crm-sub">The title and caption for each place it goes. The doctor sees these with the video.</p>
      <div className="bv-texts">
        {texts.map((t, i) => {
          const p = PLATFORMS.find((x) => x.k === t.platform)!;
          return (
            <fieldset key={t.platform} className="bv-text" disabled={locked}>
              <legend>{p.l}</legend>
              {t.platform.startsWith('youtube') && <input className="crm-input" placeholder="Title" maxLength={100} value={t.title ?? ''} onChange={(e) => upd(i, { title: e.target.value })} />}
              <textarea className="crm-textarea" rows={3} placeholder="Caption" value={t.text ?? ''} onChange={(e) => upd(i, { text: e.target.value })} />
              <input className="crm-input" placeholder="Tags, separated by commas" value={(t.tags ?? []).join(', ')} onChange={(e) => upd(i, { tags: e.target.value.split(',').map((s) => s.trim()).filter(Boolean) })} />
            </fieldset>
          );
        })}
      </div>
      {!locked && <div className="bv-actions"><button type="button" className="crm-btn is-sm" disabled={saving} onClick={() => void save()}>Save posting text</button></div>}
    </section>
  );
}

function ApproveBox({ id, toast, onDone }: { id: string; toast: (m: string) => void; onDone: () => void }) {
  const [note, setNote] = useState('');
  const [mode, setMode] = useState<'idle' | 'back'>('idle');
  const [busy, setBusy] = useState(false);
  const run = async (fn: () => Promise<unknown>, ok: string) => {
    setBusy(true);
    try { await fn(); toast(ok); onDone(); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  if (mode === 'back') {
    return (
      <span className="bv-back">
        <textarea className="crm-textarea" rows={2} placeholder="What to change" value={note} onChange={(e) => setNote(e.target.value)} />
        <button type="button" className="crm-btn is-sm" disabled={busy || !note.trim()} onClick={() => void run(() => crm.post(`/api/v1/brand/videos/${id}/send-back`, { note }), 'Sent back with your note.')}>Send back</button>
        <button type="button" className="crm-btn is-sm is-ghost" onClick={() => setMode('idle')}>Cancel</button>
      </span>
    );
  }
  return (
    <>
      <button type="button" className="crm-btn" disabled={busy} onClick={() => void run(() => crm.post(`/api/v1/brand/videos/${id}/approve`), 'Approved.')}><Check size={15} aria-hidden /> Approve</button>
      <button type="button" className="crm-btn is-ghost" disabled={busy} onClick={() => setMode('back')}><Undo2 size={15} aria-hidden /> Send back</button>
    </>
  );
}

function ScheduleBox({ id, v, versions, toast, onDone }: { id: string; v: Summary; versions: Version[]; toast: (m: string) => void; onDone: () => void }) {
  const shapes = new Set(versions.map((x) => x.shape));
  const can = PLATFORMS.filter((p) => shapes.has(p.shape) || (p.k === 'facebook' && versions.length > 0));
  const local = (iso?: string | null) => { const d = iso ? new Date(iso) : new Date(Date.now() + 3600_000); d.setMinutes(d.getMinutes() - d.getTimezoneOffset()); return d.toISOString().slice(0, 16); };
  const [at, setAt] = useState(local(v.scheduledAt));
  const [picked, setPicked] = useState<string[]>(v.platforms ? v.platforms.split(',') : can.map((p) => p.k));
  const [busy, setBusy] = useState(false);
  const save = async () => {
    setBusy(true);
    try { await crm.post(`/api/v1/brand/videos/${id}/schedule`, { at: new Date(at).toISOString(), platforms: picked }); toast('Scheduled.'); onDone(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <div className="bv-schedule">
      <label className="crm-field">When<input className="crm-input" type="datetime-local" value={at} onChange={(e) => setAt(e.target.value)} /></label>
      <span className="bv-checks">
        {can.map((p) => <label key={p.k}><input type="checkbox" checked={picked.includes(p.k)} onChange={() => setPicked((x) => (x.includes(p.k) ? x.filter((y) => y !== p.k) : [...x, p.k]))} /> {p.l}</label>)}
      </span>
      <button type="button" className="crm-btn" disabled={busy || picked.length === 0} onClick={() => void save()}><CalendarClock size={15} aria-hidden /> {v.status === 'scheduled' ? 'Change the time' : 'Schedule'}</button>
      {v.status === 'scheduled' && <span className="crm-sub">Goes out {when(v.scheduledAt)}.</span>}
    </div>
  );
}

/* ─── The hospital's logo and music for every video ──────────────────────────────────────────── */

function AssetsPanel({ toast }: { toast: (m: string) => void }) {
  const { data, reload } = useLoader(() => crm.get<Assets>('/api/v1/brand/videos/assets'), []);
  const [busy, setBusy] = useState(false);
  const [m, setM] = useState({ name: '', mood: '', licence: '' });
  const musicFile = useRef<HTMLInputElement>(null);

  const upLogo = async (f?: File) => {
    if (!f) return;
    setBusy(true);
    try { const fd = new FormData(); fd.append('file', f); await crm.upload('/api/v1/brand/videos/assets/logo', fd); toast('Logo saved.'); await reload(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const upMusic = async () => {
    const f = musicFile.current?.files?.[0];
    if (!f) return;
    setBusy(true);
    try {
      const fd = new FormData(); fd.append('file', f); fd.append('name', m.name); fd.append('mood', m.mood); fd.append('licence', m.licence);
      await crm.upload('/api/v1/brand/videos/assets/music', fd); toast('Music added.'); setM({ name: '', mood: '', licence: '' }); if (musicFile.current) musicFile.current.value = ''; await reload();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const rmMusic = async (key: string) => {
    setBusy(true);
    try { await crm.del(`/api/v1/brand/videos/assets/music?key=${encodeURIComponent(key)}`); await reload(); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  return (
    <section className="crm-card bv-assets">
      <div>
        <h3 className="crm-h"><ImagePlus size={16} aria-hidden /> Logo in the corner</h3>
        <p className="crm-sub">{data?.logo ? 'A logo is saved. Upload another to replace it.' : 'No logo yet.'} PNG with a clear background works best.</p>
        <input type="file" accept="image/png" disabled={busy} onChange={(e) => void upLogo(e.target.files?.[0])} />
      </div>
      <div>
        <h3 className="crm-h"><Music size={16} aria-hidden /> Music under the voice</h3>
        <p className="crm-sub">Only music the hospital may use: royalty-free, or bought with a licence. Say where it is from.</p>
        {(data?.music ?? []).map((x) => (
          <div key={x.key} className="bv-older-row"><strong>{x.name}</strong>{x.mood && <span className="crm-sub">{x.mood}</span>}<span className="crm-sub">{x.licence}</span>
            <button type="button" className="crm-btn is-sm is-ghost" disabled={busy} onClick={() => void rmMusic(x.key)}><Trash2 size={14} aria-hidden /></button></div>
        ))}
        <div className="bv-two">
          <input ref={musicFile} type="file" accept=".mp3,.m4a,.aac,.wav,audio/*" disabled={busy} />
          <input className="crm-input" placeholder="Name" value={m.name} onChange={(e) => setM({ ...m, name: e.target.value })} />
          <input className="crm-input" placeholder="Mood (calm, warm)" value={m.mood} onChange={(e) => setM({ ...m, mood: e.target.value })} />
          <input className="crm-input" placeholder="Where it is from" value={m.licence} onChange={(e) => setM({ ...m, licence: e.target.value })} />
        </div>
        <div className="bv-actions"><button type="button" className="crm-btn is-sm" disabled={busy || !m.licence.trim()} onClick={() => void upMusic()}>Add music</button></div>
      </div>
    </section>
  );
}
