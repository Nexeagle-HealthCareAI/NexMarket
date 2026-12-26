'use client';

import { useEffect, useMemo, useRef, useState } from 'react';
import type { DragEvent, ReactNode } from 'react';
import { ArrowLeft, CalendarClock, Check, Clapperboard, Film, ImagePlus, Music, Plus, RotateCcw, Send, Smile, Trash2, Undo2, Upload, Wand2, X } from 'lucide-react';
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
interface Range { from: number; to: number }
interface Plan {
  keep: Range[];
  captions: { on: boolean; style: string; position: string; maxWords: number; lines: Line[]; fix: Record<string, string> };
  hook?: { text: string; seconds: number } | null;
  nameStrip?: { name: string; title: string; at: number; seconds: number } | null;
  ending?: { lines: string[]; seconds: number } | null;
  logo: boolean; music?: { key?: string | null; volume: number } | null; shapes: string[]; fit: Record<string, string>;
  focusX: number; focusY: number; cleanVoice: boolean; notes?: string | null;
}
interface MemoScene { kind: string; label?: string | null; title?: string | null; lines: string[]; bubble?: string | null; say: string[]; seconds: number }
interface MemoPlan { topic: string; scenes: MemoScene[]; music?: { key?: string | null; volume: number } | null; notes?: string | null }
interface Version { n: number; planVersion: number; shape: string; label: string; seconds: number; bytes: number; width: number; height: number; at: string; url: string; poster?: string | null }
interface Feedback { by: string; byName?: string | null; at: string; text: string; version?: number | null; done: boolean }
interface PostText { platform: string; title?: string | null; text?: string | null; tags?: string[] | null }
interface Detail {
  video: Summary; sentences: Line[]; text?: string | null; plan?: Plan | null; memo?: MemoPlan | null; finishedSeconds?: number | null; captions?: Line[] | null;
  versions: Version[]; feedback: Feedback[]; texts: PostText[]; posted?: unknown; canApprove: boolean; canEdit: boolean;
}
interface MusicItem { key: string; name: string; mood?: string | null; licence?: string | null }
interface Assets { logo: boolean; memo: boolean; music: MusicItem[] }

const STATUS: Record<string, { l: string; tone: Tone }> = {
  uploading: { l: 'Uploading', tone: 'neutral' }, uploaded: { l: 'Uploaded', tone: 'neutral' }, transcribing: { l: 'Writing out the words', tone: 'neutral' },
  ready: { l: 'Ready to edit', tone: 'info' }, rendering: { l: 'Making a version', tone: 'info' }, review: { l: 'Ready to check', tone: 'warn' },
  waiting: { l: 'Waiting for the doctor', tone: 'warn' }, sent_back: { l: 'Sent back', tone: 'bad' }, approved: { l: 'Approved', tone: 'ok' },
  scheduled: { l: 'Scheduled', tone: 'info' }, posted: { l: 'Posted', tone: 'ok' }, failed: { l: 'Something failed', tone: 'bad' },
};
const BUSY = new Set(['uploading', 'uploaded', 'transcribing', 'rendering']);
const LOCKED = new Set(['waiting', 'approved', 'scheduled', 'posted']);
const LANGS = [{ k: 'hi', l: 'हिन्दी' }, { k: 'hinglish', l: 'Hinglish' }, { k: 'bn', l: 'বাংলা' }, { k: 'ur', l: 'اردو' }, { k: 'en', l: 'English' }];
const PLATFORMS = [
  { k: 'youtube_short', l: 'YouTube Shorts', shape: '9x16' }, { k: 'instagram', l: 'Instagram Reels', shape: '9x16' },
  { k: 'facebook', l: 'Facebook', shape: '9x16' }, { k: 'youtube', l: 'YouTube (wide)', shape: '16x9' },
];
const SHAPES = [{ k: '9x16', l: 'Tall · Reels, Shorts' }, { k: '16x9', l: 'Wide · YouTube' }, { k: '1x1', l: 'Square' }];
const CHIPS_CLIP = ['Cut the pauses', 'Bigger captions', 'Make a 30-second version', 'Start with the strongest line', 'Add the OPD card at the end'];
const CHIPS_MEMO = ['Make it shorter', 'Simpler words', 'Change the topic', 'Add one more tip', 'Cuter lines for the mascot'];
const SCENE_KINDS = [{ k: 'question', l: 'The question' }, { k: 'explain', l: 'The mascot explains' }, { k: 'remember', l: 'One thing to remember' }, { k: 'closing', l: 'Closing card' }];
const STEPS = ['Uploaded', 'Words written out', 'Editing', 'Doctor approves', 'Scheduled', 'Posted'];
const MEMO_STEPS = ['Scenes written', 'Editing', 'Doctor approves', 'Scheduled', 'Posted'];

const fileUrl = (p?: string | null) => (p ? `${API_ORIGIN}${p}` : undefined);
const mmss = (s: number) => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`;
const mb = (b: number) => `${(b / 1048576).toFixed(b > 100 * 1048576 ? 0 : 1)} MB`;
const when = (iso?: string | null) => (iso ? new Date(iso).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' }) : '');
const clone = <T,>(x: T): T => JSON.parse(JSON.stringify(x)) as T;

/** Which step a video is on (0-based), for the progress bar. */
function stepOf(v: Summary): number {
  const memo = v.kind === 'memo';
  const s = v.status;
  if (s === 'posted') return memo ? 4 : 5;
  if (s === 'scheduled') return memo ? 3 : 4;
  if (s === 'waiting' || s === 'approved') return memo ? 2 : 3;
  if (memo) return 1;
  if (s === 'uploading' || s === 'uploaded') return 0;
  if (s === 'transcribing') return 1;
  return 2;
}

/** The clip's kept parts after one line is cut out or put back. */
function toggleLine(keep: Range[], line: Line, cut: boolean, total: number): Range[] {
  const base = keep.length ? keep : [{ from: 0, to: total }];
  let out: Range[];
  if (cut) {
    out = [];
    for (const k of base) {
      if (line.to <= k.from || line.from >= k.to) { out.push(k); continue; }
      if (line.from > k.from) out.push({ from: k.from, to: line.from });
      if (line.to < k.to) out.push({ from: line.to, to: k.to });
    }
  } else {
    out = [...base, { from: line.from, to: line.to }].sort((a, b) => a.from - b.from);
    const merged: Range[] = [];
    for (const r of out) {
      const last = merged[merged.length - 1];
      if (last && r.from <= last.to + 0.05) last.to = Math.max(last.to, r.to);
      else merged.push({ ...r });
    }
    out = merged;
  }
  return out.filter((r) => r.to - r.from > 0.15).map((r) => ({ from: Math.round(r.from * 100) / 100, to: Math.round(r.to * 100) / 100 }));
}
const isKept = (keep: Range[], l: Line) => keep.length === 0 || keep.some((k) => l.from >= k.from - 0.2 && l.to <= k.to + 0.2);

/**
 * Videos: the doctor's clip goes up as it was shot, or the mascot's weekly video is written scene by scene. Claude (through the
 * connector) or the team makes the edit; he approves one version; it goes out on the day picked.
 */
export function BrandVideos({ toast }: { toast: (m: string) => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<ListRes>('/api/v1/brand/videos'), []);
  const [open, setOpen] = useState<string | null>(null);
  const [file, setFile] = useState<File | null>(null);
  const [showAssets, setShowAssets] = useState(false);
  const [filter, setFilter] = useState('all');
  const [drag, setDrag] = useState(false);
  const [makingMemo, setMakingMemo] = useState(false);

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

  const needsMe = (v: Summary) => (data.canApprove && !data.canEdit ? v.status === 'waiting' : ['ready', 'review', 'sent_back', 'failed', 'approved'].includes(v.status));
  const FILTERS: { k: string; l: string; test: (v: Summary) => boolean }[] = [
    { k: 'all', l: 'All', test: () => true },
    { k: 'me', l: 'Needs me', test: needsMe },
    { k: 'doctor', l: 'With the doctor', test: (v) => v.status === 'waiting' },
    { k: 'memo', l: 'Mascot', test: (v) => v.kind === 'memo' },
    { k: 'posted', l: 'Posted', test: (v) => v.status === 'posted' || v.status === 'scheduled' },
  ];
  const shown = data.videos.filter((FILTERS.find((f) => f.k === filter) ?? FILTERS[0]).test);
  const n = (s: string[]) => data.videos.filter((v) => s.includes(v.status)).length;

  const newMemo = async () => {
    const title = window.prompt('This week\'s mascot video topic (for example: पानी, पथरी से बचाव)');
    if (!title?.trim()) return;
    setMakingMemo(true);
    try { const v = await crm.post<Summary>('/api/v1/brand/videos/memo', { title: title.trim(), lang: 'hi' }); setOpen(v.id); }
    catch (e) { toast(friendlyError(e)); } finally { setMakingMemo(false); }
  };
  const onDrop = (e: DragEvent<HTMLLabelElement>) => {
    e.preventDefault(); setDrag(false);
    const f = e.dataTransfer.files?.[0];
    if (f && f.type.startsWith('video/')) setFile(f); else if (f) toast('That isn\'t a video file.');
  };

  return (
    <div className="bs-stack">
      <div className="bv-head">
        <div><h2 className="crm-h" style={{ margin: 0 }}>Videos</h2><span className="crm-sub">The doctor&apos;s clips and the mascot&apos;s weekly video, edited, approved and posted from one place</span></div>
        <span style={{ flex: 1 }} />
        {data.canEdit && <button type="button" className="crm-btn is-sm is-ghost" onClick={() => setShowAssets((x) => !x)}><ImagePlus size={15} aria-hidden /> Logo, mascot and music</button>}
        {data.canEdit && <button type="button" className="crm-btn is-sm is-ghost" disabled={makingMemo} onClick={() => void newMemo()}><Smile size={15} aria-hidden /> New mascot video</button>}
      </div>
      {showAssets && <AssetsPanel toast={toast} />}

      <div className="bv-top">
        {data.canEdit && !file && (
          <label className={`bv-drop ${drag ? 'is-over' : ''}`} onDragOver={(e) => { e.preventDefault(); setDrag(true); }} onDragLeave={() => setDrag(false)} onDrop={onDrop}>
            <span className="bv-drop-ic"><Upload size={24} aria-hidden /></span>
            <span className="bv-drop-tx"><strong>Drop his clip here, or tap to choose</strong><span>Straight from the phone, as recorded. Up to {mb(data.maxBytes)}. Keep the page open while it uploads.</span></span>
            <input type="file" className="bv-hidden" accept="video/mp4,video/quicktime,video/webm,video/x-matroska,.mp4,.mov,.m4v,.webm,.mkv" onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
          </label>
        )}
        {file && <UploadForm file={file} chunkBytes={data.chunkBytes} maxBytes={data.maxBytes} toast={toast} onCancel={() => setFile(null)} onDone={(id) => { setFile(null); setOpen(id); }} />}
        <div className="bv-kpis">
          <div className="bv-kpi"><span>Being edited</span><strong>{n(['uploaded', 'transcribing', 'ready', 'rendering', 'review', 'sent_back'])}</strong></div>
          <div className={`bv-kpi ${data.waiting ? 'is-warn' : ''}`}><span>Waiting for the doctor</span><strong>{data.waiting}</strong></div>
          <div className="bv-kpi"><span>Scheduled</span><strong>{n(['approved', 'scheduled'])}</strong></div>
          <div className="bv-kpi"><span>Posted</span><strong>{n(['posted'])}</strong></div>
        </div>
      </div>

      <div className="bv-filters" role="tablist" aria-label="Show">
        {FILTERS.map((f) => {
          const count = data.videos.filter(f.test).length;
          return <button key={f.k} type="button" role="tab" aria-selected={filter === f.k} className={`bv-filter ${filter === f.k ? 'is-on' : ''}`} onClick={() => setFilter(f.k)}>{f.l} {count}</button>;
        })}
      </div>

      {data.videos.length === 0 && <Empty title="No videos yet">Upload the doctor&apos;s clip as recorded, or start this week&apos;s mascot video. Then ask Claude in plain words how to edit it.</Empty>}
      {data.videos.length > 0 && shown.length === 0 && <p className="crm-sub">Nothing here right now.</p>}
      <div className="bv-grid">
        {shown.map((v) => {
          const st = STATUS[v.status] ?? STATUS.ready;
          return (
            <button key={v.id} type="button" className="crm-card bv-tile" onClick={() => setOpen(v.id)}>
              <span className="bv-thumb">
                {v.poster ? <img src={fileUrl(v.poster)} alt="" loading="lazy" /> : v.kind === 'memo' ? <Smile size={28} aria-hidden /> : <Film size={28} aria-hidden />}
                {v.seconds > 0 && <span className="bv-len">{mmss(v.seconds)}</span>}
                {v.kind === 'memo' && <span className="bv-kind">Mascot</span>}
              </span>
              <span className="bv-tile-body">
                <strong>{v.title}</strong>
                <span className="bv-row"><Pill tone={st.tone}>{v.status === 'review' ? `Version ${v.latestVersion} ready to check` : st.l}</Pill></span>
                <span className="crm-sub">{v.status === 'scheduled' ? `Goes out ${when(v.scheduledAt)}` : `${v.openFeedback > 0 ? `${v.openFeedback} change${v.openFeedback > 1 ? 's' : ''} asked · ` : ''}${when(v.updatedAt)}`}</span>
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

function UploadForm({ file, chunkBytes, maxBytes, toast, onCancel, onDone }: { file: File; chunkBytes: number; maxBytes: number; toast: (m: string) => void; onCancel: () => void; onDone: (id: string) => void }) {
  const [title, setTitle] = useState(file.name.replace(/\.[^.]+$/, ''));
  const [lang, setLang] = useState('hi');
  const [progress, setProgress] = useState<number | null>(null);
  const [err, setErr] = useState<string | null>(file.size > maxBytes ? `The clip is ${mb(file.size)}. Clips can be up to ${mb(maxBytes)}.` : null);
  const stop = useRef(false);
  useEffect(() => () => { stop.current = true; }, []);

  const go = async () => {
    setErr(null); setProgress(0);
    try {
      const made = await crm.post<{ id: string; chunkBytes: number; chunks: number }>('/api/v1/brand/videos', { title: title.trim() || file.name, lang, fileName: file.name, bytes: file.size, kind: 'doctor' });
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
      <div className="bv-row"><Film size={18} aria-hidden /><strong>{file.name}</strong><span className="crm-sub">{mb(file.size)}</span></div>
      <div className="bv-two">
        <label className="crm-field">Name it<input className="crm-input" value={title} maxLength={120} disabled={progress !== null} onChange={(e) => setTitle(e.target.value)} /></label>
        <label className="crm-field">Spoken in<select className="crm-select" value={lang} disabled={progress !== null} onChange={(e) => setLang(e.target.value)}>{LANGS.map((l) => <option key={l.k} value={l.k}>{l.l}</option>)}</select></label>
      </div>
      {progress !== null && (
        <div className="bv-progress" role="progressbar" aria-valuenow={progress} aria-valuemin={0} aria-valuemax={100}>
          <span style={{ width: `${progress}%` }} /><em>{progress}% uploaded. Keep this page open.</em>
        </div>
      )}
      {err && <div className="crm-error" role="alert">{err}</div>}
      <div className="bv-actions">
        <button type="button" className="crm-btn" disabled={progress !== null || file.size > maxBytes} onClick={() => void go()}><Upload size={15} aria-hidden /> Upload</button>
        <button type="button" className="crm-btn is-ghost" onClick={() => { stop.current = true; onCancel(); }}>Cancel</button>
      </div>
    </section>
  );
}

/* ─── One video ───────────────────────────────────────────────────────────────────────────── */

function VideoDetail({ id, toast, onBack }: { id: string; toast: (m: string) => void; onBack: () => void }) {
  const { data, error, loading, reload, setData } = useLoader(() => crm.get<Detail>(`/api/v1/brand/videos/${id}`), [id]);
  const [busyAct, setBusyAct] = useState<string | null>(null);
  const [plan, setPlan] = useState<Plan | null>(null);
  const [memo, setMemo] = useState<MemoPlan | null>(null);
  const [dirty, setDirty] = useState(false);
  const [music, setMusic] = useState<MusicItem[]>([]);
  const status = data?.video.status;
  const planVersion = data?.video.planVersion;

  useEffect(() => {
    if (!status || !BUSY.has(status)) return;
    const t = setInterval(() => void reload(), 6000);
    return () => clearInterval(t);
  }, [status, reload]);
  // Take the saved plan whenever a new plan version arrives (Claude may have changed it through the connector).
  useEffect(() => {
    if (!data) return;
    setPlan(data.plan ? clone(data.plan) : null);
    setMemo(data.memo ? clone(data.memo) : null);
    setDirty(false);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [planVersion, data?.video.id]);
  useEffect(() => { crm.get<Assets>('/api/v1/brand/videos/assets').then((a) => setMusic(a.music)).catch(() => undefined); }, []);

  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={520} />;
  if (!data) return null;
  const v = data.video;
  const isMemo = v.kind === 'memo';
  const st = STATUS[v.status] ?? STATUS.ready;
  const locked = LOCKED.has(v.status);
  const canChange = data.canEdit && !locked && v.status !== 'rendering' && !BUSY.has(v.status);
  const steps = isMemo ? MEMO_STEPS : STEPS;
  const step = stepOf(v);

  const act = async (key: string, fn: () => Promise<unknown>, ok: string) => {
    setBusyAct(key);
    try { await fn(); toast(ok); await reload(); } catch (e) { toast(friendlyError(e)); } finally { setBusyAct(null); }
  };
  const makeVersion = () => act('render', async () => {
    if (isMemo && memo) {
      const r = await crm.put<{ flags: { why: string }[] }>(`/api/v1/brand/videos/${id}/memo`, { plan: memo, render: true });
      if (r.flags.length) toast(`Check the wording: ${r.flags.map((f) => f.why).join(' ')}`);
    } else if (plan && dirty) {
      const r = await crm.put<{ flags: { why: string }[] }>(`/api/v1/brand/videos/${id}/plan`, { plan, render: true });
      if (r.flags.length) toast(`Check the wording: ${r.flags.map((f) => f.why).join(' ')}`);
    } else await crm.post(`/api/v1/brand/videos/${id}/render`);
  }, `Making version ${v.latestVersion + 1}.`);
  const editPlan = (p: Partial<Plan>) => { if (plan) { setPlan({ ...plan, ...p }); setDirty(true); } };
  const editMemo = (m: MemoPlan) => { setMemo(m); setDirty(true); };

  const primary = (() => {
    if (data.canEdit && (v.status === 'review' || v.status === 'sent_back') && v.latestVersion > 0)
      return <button type="button" className="crm-btn" disabled={busyAct !== null} onClick={() => void act('submit', () => crm.post(`/api/v1/brand/videos/${id}/submit`, { version: v.latestVersion }), 'Sent to the doctor.')}><Send size={15} aria-hidden /> Send version {v.latestVersion} to the doctor</button>;
    return null;
  })();

  return (
    <div className="bs-stack">
      <div className="bv-head">
        <button type="button" className="crm-btn is-sm is-ghost" onClick={onBack}><ArrowLeft size={15} aria-hidden /> All videos</button>
        <h2 className="crm-h bv-title">{isMemo && <span className="bv-kind is-inline">Mascot</span>}{v.title}</h2>
        <Pill tone={st.tone}>{v.status === 'review' ? `Version ${v.latestVersion} ready to check` : st.l}</Pill>
        <span style={{ flex: 1 }} />
        {primary}
        {data.canApprove && v.status === 'waiting' && <ApproveBox id={id} toast={toast} onDone={reload} />}
      </div>

      <ol className="bv-steps" aria-label="Progress">
        {steps.map((s, i) => (
          <li key={s} className={i < step ? 'is-done' : i === step ? 'is-now' : ''} aria-current={i === step ? 'step' : undefined}>
            <span className="bv-step-dot">{i < step ? <Check size={13} aria-hidden /> : i + 1}</span>{s}
          </li>
        ))}
      </ol>

      {BUSY.has(v.status) && (
        <div className="crm-card bv-note"><Clapperboard size={18} aria-hidden />
          <span>{v.status === 'rendering' ? (isMemo ? 'Making the mascot video. About half a minute.' : 'Making the new version. About a minute for each shape.') : v.status === 'uploading' ? 'The upload did not finish. Upload the clip again.' : 'Writing out what he says, word by word, so the pauses and slips can be cut. About a minute.'}</span>
        </div>
      )}
      {v.status === 'failed' && <div className="crm-error" role="alert">{v.error ?? 'Something failed.'}</div>}
      {v.status === 'ready' && v.error && <div className="crm-card bv-note"><span>{v.error}</span></div>}
      {v.status === 'sent_back' && v.note && <div className="crm-card bv-note is-bad"><Undo2 size={18} aria-hidden /><span><strong>The doctor sent it back:</strong> {v.note}</span></div>}

      <div className="bv-cols">
        <div className="bv-main">
          <Player data={data} />
          {!isMemo && data.sentences.length > 0 && plan && <Words lines={data.sentences} keep={plan.keep} total={v.seconds} editable={canChange} onKeep={(keep) => editPlan({ keep })} />}
          {isMemo && memo && <MemoScenes plan={memo} editable={canChange} onChange={editMemo} />}
        </div>
        <aside className="bv-side">
          <Changes id={id} data={data} chips={isMemo ? CHIPS_MEMO : CHIPS_CLIP} toast={toast} onSaved={reload}
            make={canChange && (isMemo ? !!memo : !!plan) ? { label: `Make version ${v.latestVersion + 1}${dirty ? ' with my changes' : ''}`, busy: busyAct === 'render', run: () => void makeVersion() } : null} />
          {canChange && !isMemo && plan && <Look plan={plan} music={music} onChange={editPlan} />}
          {canChange && isMemo && memo && (
            <section className="crm-card bv-card">
              <h3 className="crm-h">Music</h3>
              <select className="crm-select" aria-label="Music" value={memo.music?.key ?? ''} onChange={(e) => editMemo({ ...memo, music: e.target.value ? { key: e.target.value, volume: memo.music?.volume ?? 0.18 } : null })}>
                <option value="">No music</option>{music.map((m) => <option key={m.key} value={m.key}>{m.name}{m.mood ? ` (${m.mood})` : ''}</option>)}
              </select>
              <p className="crm-sub">The mascot has no voice yet: what it says shows in the bar at the bottom. A voice comes once the Sarvam key is added.</p>
            </section>
          )}
          <Versions data={data} />
        </aside>
      </div>

      {data.canEdit && v.latestVersion > 0 && <PostTexts id={id} data={data} locked={['scheduled', 'posted'].includes(v.status)} toast={toast} onSaved={(texts) => setData({ ...data, texts })} />}

      <section className="crm-card bv-card">
        <h3 className="crm-h">Approval and posting</h3>
        {v.status === 'waiting' && !data.canApprove && <p className="crm-sub">With the doctor, who sees it in Brand Studio and gets a notification.</p>}
        {(v.status === 'review' || v.status === 'sent_back') && <p className="crm-sub">Check the version, write the posting text, then send it to the doctor with the button at the top.</p>}
        {data.canEdit && (v.status === 'approved' || v.status === 'scheduled') && <ScheduleBox id={id} v={v} versions={data.versions.filter((x) => x.n === v.approvedVersion)} toast={toast} onDone={reload} />}
        {v.status === 'posted' && <p className="crm-sub">Posted on {v.platforms?.split(',').map((p) => PLATFORMS.find((x) => x.k === p)?.l ?? p).join(', ')}.</p>}
        <div className="bv-actions">
          {data.canEdit && ['waiting', 'approved', 'scheduled'].includes(v.status) && (
            <button type="button" className="crm-btn is-ghost" disabled={busyAct !== null} onClick={() => void act('reopen', () => crm.post(`/api/v1/brand/videos/${id}/reopen`), 'Taken back for changes.')}>
              <RotateCcw size={15} aria-hidden /> Take it back for changes
            </button>
          )}
          {data.canEdit && !locked && v.status !== 'rendering' && (
            <button type="button" className="crm-btn is-ghost" disabled={busyAct !== null} onClick={() => { if (window.confirm('Delete this video and every version of it?')) void act('del', () => crm.del(`/api/v1/brand/videos/${id}`), 'Deleted.').then(onBack); }}>
              <Trash2 size={15} aria-hidden /> Delete
            </button>
          )}
        </div>
      </section>
    </div>
  );
}

function Player({ data }: { data: Detail }) {
  const v = data.video;
  const latest = data.versions.filter((x) => x.n === v.latestVersion);
  const [shape, setShape] = useState<string | null>(null);
  const cur = latest.find((x) => x.shape === shape) ?? latest[0];
  return (
    <section className="crm-card bv-card">
      <div className="bv-row">
        {latest.length > 1 && (
          <div className="bv-seg" role="tablist" aria-label="Shape">
            {latest.map((x) => <button key={x.shape} type="button" role="tab" aria-selected={cur?.shape === x.shape} className={cur?.shape === x.shape ? 'is-on' : ''} onClick={() => setShape(x.shape)}>{SHAPES.find((s) => s.k === x.shape)?.l ?? x.label}</button>)}
          </div>
        )}
        {latest.length <= 1 && <h3 className="crm-h" style={{ margin: 0 }}>{v.latestVersion > 0 ? `Version ${v.latestVersion}` : v.kind === 'memo' ? 'The mascot video' : 'The clip'}</h3>}
        <span style={{ flex: 1 }} />
        {data.finishedSeconds != null && <span className="crm-sub">{v.kind === 'memo' ? `${mmss(data.finishedSeconds)} long` : `${mmss(data.finishedSeconds)} after cuts, from ${mmss(v.seconds)}`}</span>}
        {cur && <a className="crm-sub" href={fileUrl(cur.url)} download>Download</a>}
      </div>
      <div className="bv-stage">
        {cur ? <video key={cur.url} className={`bv-video is-${cur.shape}`} src={fileUrl(cur.url)} poster={fileUrl(cur.poster)} controls preload="metadata" playsInline />
          : <div className="bv-empty-stage">{v.kind === 'memo' ? 'Write the scenes, then press Make version 1.' : 'No version yet. Ask for a change, or press Make version.'}</div>}
      </div>
      {v.approvedVersion && <p className="crm-sub" style={{ margin: 0 }}>Version {v.approvedVersion} approved by {v.approvedBy}{v.approvedAt ? `, ${when(v.approvedAt)}` : ''}</p>}
    </section>
  );
}

/** What he says, line by line, kept or cut. A click cuts a line or puts it back. */
function Words({ lines, keep, total, editable, onKeep }: { lines: Line[]; keep: Range[]; total: number; editable: boolean; onKeep: (k: Range[]) => void }) {
  const segs = useMemo(() => {
    const out: { kept: boolean; w: number }[] = [];
    const ks = keep.length ? keep : [{ from: 0, to: total }];
    let t = 0;
    for (const k of ks) { if (k.from > t) out.push({ kept: false, w: k.from - t }); out.push({ kept: true, w: k.to - k.from }); t = k.to; }
    if (total > t) out.push({ kept: false, w: total - t });
    return out;
  }, [keep, total]);
  return (
    <section className="crm-card bv-card">
      <div className="bv-row"><h3 className="crm-h" style={{ margin: 0 }}>What stays and what is cut</h3>{editable && <span className="crm-sub">Click a line to cut it or put it back</span>}</div>
      <div className="bv-strip" aria-hidden="true">{segs.map((s, i) => <span key={i} className={s.kept ? 'is-kept' : 'is-cut'} style={{ flex: s.w }} />)}</div>
      <ul className="bv-lines">
        {lines.map((l, i) => {
          const kept = isKept(keep, l);
          return (
            <li key={i}>
              <button type="button" disabled={!editable} className={kept ? '' : 'is-cut'} onClick={() => onKeep(toggleLine(keep, l, kept, total))} aria-pressed={!kept}>
                <span className="bv-time">{mmss(l.from)}</span><span className="bv-line-tx">{l.text}</span><span className="bv-tag">{kept ? 'Kept' : 'Cut'}</span>
              </button>
            </li>
          );
        })}
      </ul>
    </section>
  );
}

function MemoScenes({ plan, editable, onChange }: { plan: MemoPlan; editable: boolean; onChange: (p: MemoPlan) => void }) {
  const set = (i: number, s: Partial<MemoScene>) => onChange({ ...plan, scenes: plan.scenes.map((x, j) => (j === i ? { ...x, ...s } : x)) });
  const lines = (t: string) => t.split('\n').map((x) => x.trim()).filter(Boolean);
  const total = plan.scenes.reduce((a, s) => a + s.seconds, 0) - 0.4 * Math.max(0, plan.scenes.length - 1);
  return (
    <section className="crm-card bv-card">
      <div className="bv-row"><h3 className="crm-h" style={{ margin: 0 }}>Scenes</h3><span className="crm-sub">{plan.scenes.length} scenes · about {mmss(Math.max(0, total))}</span></div>
      <div className="bv-scenes">
        {plan.scenes.map((s, i) => (
          <fieldset key={i} className={`bv-scene is-${s.kind}`} disabled={!editable}>
            <legend>
              <span className="bv-scene-n">{i + 1}</span>
              <select className="crm-select is-sm" aria-label="Kind of scene" value={s.kind} onChange={(e) => set(i, { kind: e.target.value })}>{SCENE_KINDS.map((k) => <option key={k.k} value={k.k}>{k.l}</option>)}</select>
              <label className="bv-secs"><input className="crm-input is-sm" type="number" min={2.5} max={20} step={0.5} value={s.seconds} onChange={(e) => set(i, { seconds: Number(e.target.value) || 5 })} /> sec</label>
              {editable && plan.scenes.length > 2 && <button type="button" className="crm-btn is-sm is-ghost" aria-label={`Remove scene ${i + 1}`} onClick={() => onChange({ ...plan, scenes: plan.scenes.filter((_, j) => j !== i) })}><X size={14} aria-hidden /></button>}
            </legend>
            {s.kind !== 'closing' && <label className="crm-field">Small line on top<input className="crm-input" maxLength={30} value={s.label ?? ''} onChange={(e) => set(i, { label: e.target.value })} /></label>}
            {s.kind !== 'explain' && <label className="crm-field">{s.kind === 'closing' ? 'Goodbye line' : 'Big title'}<input className="crm-input" maxLength={40} value={s.title ?? ''} onChange={(e) => set(i, { title: e.target.value })} /></label>}
            {s.kind === 'question' && <label className="crm-field">Speech bubble<input className="crm-input" maxLength={18} value={s.bubble ?? ''} onChange={(e) => set(i, { bubble: e.target.value })} /></label>}
            {s.kind !== 'question' && (
              <label className="crm-field">{s.kind === 'explain' ? 'Points, one per line (up to 4)' : s.kind === 'remember' ? 'The line under the title' : 'Card lines, one per line (the last one is highlighted)'}
                <textarea className="crm-textarea" rows={s.kind === 'closing' ? 5 : 3} defaultValue={s.lines.join('\n')} onBlur={(e) => set(i, { lines: lines(e.target.value) })} />
              </label>
            )}
            <label className="crm-field">What the mascot says, one sentence per line
              <textarea className="crm-textarea" rows={2} defaultValue={s.say.join('\n')} onBlur={(e) => set(i, { say: lines(e.target.value) })} />
            </label>
          </fieldset>
        ))}
      </div>
      {editable && plan.scenes.length < 8 && (
        <div className="bv-actions"><button type="button" className="crm-btn is-sm is-ghost" onClick={() => onChange({ ...plan, scenes: [...plan.scenes.slice(0, -1), { kind: 'explain', label: '', lines: [], say: [], seconds: 5 }, ...plan.scenes.slice(-1)] })}><Plus size={14} aria-hidden /> Add a scene</button></div>
      )}
    </section>
  );
}

function Changes({ id, data, chips, toast, onSaved, make }: { id: string; data: Detail; chips: string[]; toast: (m: string) => void; onSaved: () => void; make: { label: string; busy: boolean; run: () => void } | null }) {
  const [text, setText] = useState('');
  const [saving, setSaving] = useState(false);
  const save = async () => {
    setSaving(true);
    try { await crm.post(`/api/v1/brand/videos/${id}/feedback`, { text, version: data.video.latestVersion || null }); setText(''); toast('Noted. Ask Claude to make it, or change it here.'); onSaved(); }
    catch (e) { toast(friendlyError(e)); } finally { setSaving(false); }
  };
  return (
    <section className="crm-card bv-card">
      <h3 className="crm-h"><Wand2 size={16} aria-hidden /> Ask for a change</h3>
      <label htmlFor="bv-ask" className="crm-sub">Say it the way you would to an editor. Claude reads these through the connector and makes the next version.</label>
      <textarea id="bv-ask" className="crm-textarea" rows={3} value={text} maxLength={1500} placeholder="Cut the cough at 0:42 and make the captions a bit bigger" onChange={(e) => setText(e.target.value)} />
      <div className="bv-chips">
        {chips.map((c) => <button key={c} type="button" className={`bv-chip ${text.includes(c) ? 'is-on' : ''}`} onClick={() => setText((t) => (t.includes(c) ? t : t ? `${t.replace(/[.\s]+$/, '')}. ${c}` : c))}>{c}</button>)}
      </div>
      <div className="bv-actions">
        <button type="button" className="crm-btn is-sm is-ghost" disabled={saving || !text.trim()} onClick={() => void save()}>Add to the list</button>
        {make && <button type="button" className="crm-btn is-sm bv-make" disabled={make.busy} onClick={make.run}><Clapperboard size={14} aria-hidden /> {make.label}</button>}
      </div>
      {data.feedback.length > 0 && (
        <ul className="bv-feedback">
          {[...data.feedback].reverse().map((f, i) => (
            <li key={i} className={f.done ? 'is-done' : ''}>
              {f.done ? <Check size={14} aria-hidden /> : <span className="bv-dot" aria-hidden />}
              <span><strong>{f.byName ?? 'Someone'}</strong>{f.version ? ` on v${f.version}` : ''}: {f.text} <span className="crm-sub">· {when(f.at)}{f.done ? ' · done' : ''}</span></span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/** The look: caption style and place, the opening line, shapes, music, logo, voice. */
function Look({ plan, music, onChange }: { plan: Plan; music: MusicItem[]; onChange: (p: Partial<Plan>) => void }) {
  const caps = plan.captions;
  const toggleShape = (k: string) => onChange({ shapes: plan.shapes.includes(k) ? plan.shapes.filter((s) => s !== k) : [...plan.shapes, k] });
  return (
    <section className="crm-card bv-card">
      <h3 className="crm-h">Look</h3>
      <div className="bv-field"><span>Captions</span>
        <div className="bv-swatches">
          {[{ k: 'bold', l: 'Bold' }, { k: 'box', l: 'Box' }, { k: 'yellow', l: 'Yellow' }, { k: 'off', l: 'None' }].map((c) => {
            const on = c.k === 'off' ? !caps.on : caps.on && caps.style === c.k;
            return (
              <button key={c.k} type="button" aria-pressed={on} className={`bv-swatch is-${c.k} ${on ? 'is-on' : ''}`}
                onClick={() => onChange({ captions: { ...caps, on: c.k !== 'off', style: c.k === 'off' ? caps.style : c.k } })}><span>{c.l}</span></button>
            );
          })}
        </div>
      </div>
      <div className="bv-field"><span>Caption place</span>
        <div className="bv-seg">{[{ k: 'bottom', l: 'Low' }, { k: 'middle', l: 'Middle' }].map((p) => <button key={p.k} type="button" aria-pressed={caps.position === p.k} className={caps.position === p.k ? 'is-on' : ''} onClick={() => onChange({ captions: { ...caps, position: p.k } })}>{p.l}</button>)}</div>
      </div>
      <label className="crm-field">Opening line on screen
        <input className="crm-input" value={plan.hook?.text ?? ''} maxLength={80} onChange={(e) => onChange({ hook: e.target.value ? { text: e.target.value, seconds: plan.hook?.seconds ?? 3 } : null })} />
      </label>
      <div className="bv-field"><span>Shapes</span>
        <span className="bv-checks">{SHAPES.map((s) => <label key={s.k}><input type="checkbox" checked={plan.shapes.includes(s.k)} onChange={() => toggleShape(s.k)} /> {s.l}</label>)}</span>
      </div>
      <label className="crm-field">Music under the voice
        <select className="crm-select" value={plan.music?.key ?? ''} onChange={(e) => onChange({ music: e.target.value ? { key: e.target.value, volume: plan.music?.volume ?? 0.1 } : null })}>
          <option value="">No music</option>{music.map((m) => <option key={m.key} value={m.key}>{m.name}{m.mood ? ` (${m.mood})` : ''}</option>)}
        </select>
      </label>
      <span className="bv-checks">
        <label><input type="checkbox" checked={plan.logo} onChange={(e) => onChange({ logo: e.target.checked })} /> Hospital logo</label>
        <label><input type="checkbox" checked={plan.cleanVoice} onChange={(e) => onChange({ cleanVoice: e.target.checked })} /> Clean up the voice</label>
      </span>
    </section>
  );
}

function Versions({ data }: { data: Detail }) {
  const ns = [...new Set(data.versions.map((x) => x.n))];
  if (ns.length === 0) return null;
  return (
    <section className="crm-card bv-card">
      <h3 className="crm-h">Versions</h3>
      {ns.map((n) => {
        const xs = data.versions.filter((x) => x.n === n);
        return (
          <div key={n} className="bv-older-row">
            <strong>Version {n}{data.video.approvedVersion === n ? ' · approved' : ''}</strong>
            <span className="crm-sub">{xs.map((x) => <a key={x.shape} href={fileUrl(x.url)} target="_blank" rel="noreferrer">{SHAPES.find((s) => s.k === x.shape)?.l.split(' ·')[0] ?? x.label}</a>).reduce<ReactNode[]>((a, el, i) => (i ? [...a, ', ', el] : [el]), [])} · {when(xs[0]?.at)}</span>
          </div>
        );
      })}
    </section>
  );
}

function PostTexts({ id, data, locked, toast, onSaved }: { id: string; data: Detail; locked: boolean; toast: (m: string) => void; onSaved: (t: PostText[]) => void }) {
  const shapes = new Set(data.versions.filter((x) => x.n === data.video.latestVersion).map((x) => x.shape));
  const plats = PLATFORMS.filter((p) => shapes.has(p.shape) || p.k === 'facebook');
  const initial = useMemo(() => plats.map((p) => data.texts.find((t) => t.platform === p.k) ?? { platform: p.k, title: '', text: '', tags: [] }),
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [data.texts, data.video.latestVersion]);
  const [texts, setTexts] = useState<PostText[]>(initial);
  useEffect(() => setTexts(initial), [initial]);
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
    <section className="crm-card bv-card">
      <div className="bv-row"><h3 className="crm-h" style={{ margin: 0 }}>Posting text</h3><span className="crm-sub">The doctor sees these with the video when approving it</span></div>
      <div className="bv-texts">
        {texts.map((t, i) => {
          const p = PLATFORMS.find((x) => x.k === t.platform)!;
          const empty = !(t.text ?? '').trim();
          return (
            <fieldset key={t.platform} className={`bv-text ${empty ? 'is-empty' : ''}`} disabled={locked}>
              <legend>{p.l}{empty && <span className="bv-missing"> · not written yet</span>}</legend>
              {t.platform.startsWith('youtube') && <input className="crm-input" aria-label={`${p.l} title`} placeholder="Title" maxLength={100} value={t.title ?? ''} onChange={(e) => upd(i, { title: e.target.value })} />}
              <textarea className="crm-textarea" aria-label={`${p.l} caption`} rows={3} placeholder="Caption" value={t.text ?? ''} onChange={(e) => upd(i, { text: e.target.value })} />
              <input className="crm-input" aria-label={`${p.l} tags`} placeholder="Tags, separated by commas" value={(t.tags ?? []).join(', ')} onChange={(e) => upd(i, { tags: e.target.value.split(',').map((s) => s.trim()).filter(Boolean) })} />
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
        <textarea className="crm-textarea" rows={2} aria-label="What to change" placeholder="What to change" value={note} onChange={(e) => setNote(e.target.value)} />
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

/* ─── The hospital's logo, mascot and music for every video ────────────────────────────────────── */

function AssetsPanel({ toast }: { toast: (m: string) => void }) {
  const { data, reload } = useLoader(() => crm.get<Assets>('/api/v1/brand/videos/assets'), []);
  const [busy, setBusy] = useState(false);
  const [m, setM] = useState({ name: '', mood: '', licence: '' });
  const musicFile = useRef<HTMLInputElement>(null);

  const upPng = async (kind: 'logo' | 'memo', f?: File) => {
    if (!f) return;
    setBusy(true);
    try { const fd = new FormData(); fd.append('file', f); await crm.upload(`/api/v1/brand/videos/assets/${kind}`, fd); toast(kind === 'memo' ? 'Mascot saved.' : 'Logo saved.'); await reload(); }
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
        <p className="crm-sub">{data?.logo ? 'A logo is saved. Upload another to replace it.' : 'No logo yet.'} PNG with a clear background.</p>
        <input type="file" accept="image/png" aria-label="Logo PNG" disabled={busy} onChange={(e) => void upPng('logo', e.target.files?.[0])} />
      </div>
      <div>
        <h3 className="crm-h"><Smile size={16} aria-hidden /> Mascot</h3>
        <p className="crm-sub">{data?.memo ? 'The mascot is saved. Upload another picture to replace it.' : 'Not uploaded yet.'} The original PNG with a clear background, standing and facing the camera.</p>
        <input type="file" accept="image/png" aria-label="Mascot PNG" disabled={busy} onChange={(e) => void upPng('memo', e.target.files?.[0])} />
      </div>
      <div className="bv-assets-wide">
        <h3 className="crm-h"><Music size={16} aria-hidden /> Music under the voice</h3>
        <p className="crm-sub">Only music the hospital may use: royalty-free, or bought with a licence. Say where it is from.</p>
        {(data?.music ?? []).map((x) => (
          <div key={x.key} className="bv-older-row"><strong>{x.name}</strong>{x.mood && <span className="crm-sub">{x.mood}</span>}<span className="crm-sub">{x.licence}</span>
            <button type="button" className="crm-btn is-sm is-ghost" aria-label={`Remove ${x.name}`} disabled={busy} onClick={() => void rmMusic(x.key)}><Trash2 size={14} aria-hidden /></button></div>
        ))}
        <div className="bv-two">
          <input ref={musicFile} type="file" aria-label="Music file" accept=".mp3,.m4a,.aac,.wav,audio/*" disabled={busy} />
          <input className="crm-input" aria-label="Music name" placeholder="Name" value={m.name} onChange={(e) => setM({ ...m, name: e.target.value })} />
          <input className="crm-input" aria-label="Mood" placeholder="Mood (calm, warm)" value={m.mood} onChange={(e) => setM({ ...m, mood: e.target.value })} />
          <input className="crm-input" aria-label="Where it is from" placeholder="Where it is from" value={m.licence} onChange={(e) => setM({ ...m, licence: e.target.value })} />
        </div>
        <div className="bv-actions"><button type="button" className="crm-btn is-sm" disabled={busy || !m.licence.trim()} onClick={() => void upMusic()}>Add music</button></div>
      </div>
    </section>
  );
}
