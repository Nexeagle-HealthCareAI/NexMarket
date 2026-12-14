'use client';

import { useMemo, useState } from 'react';
import { Check, Clapperboard, Plus, RotateCcw, Send, SkipForward, Video } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Pill, Skeleton, friendlyError, useCopy, useLoader } from '@/components/crm/ui';
import { PLAN_STATUS, dayLabel, weekLabel } from './BrandWeekly';
import type { Flag } from './shared';

interface Mark { platform: string; url?: string | null; at: string; views?: number | null; likes?: number | null; comments?: number | null; shares?: number | null }
interface Similar { id: string; day: string; topic: string; kind: string; score: number }
interface Script {
  id: string; day: string; week: string; topic: string; theme: string; lang: string; hook: string; script: string; close: string; screen?: string | null;
  caption?: string | null; tags: string[]; status: string; note?: string | null; approvedBy?: string | null; recordedAt?: string | null; marks: Mark[];
  seconds: number; views: number; flags: Flag[]; similar: Similar[];
}
interface ScriptsRes { items: Script[]; platforms: string[]; themes: string[]; thisWeek: string; doctor: { name: string; title: string }; canEdit: boolean; canApprove: boolean }

const PLAT: Record<string, string> = { instagram: 'Instagram', facebook: 'Facebook', youtube: 'YouTube', snapchat: 'Snapchat', sharechat: 'ShareChat', wachannel: 'WhatsApp Channel' };
const THEME: Record<string, string> = { trust: 'Trust', fear: 'Easing fear', family: 'Family', dignity: 'Dignity', hope: 'Hope', habit: 'Daily habit', myth: 'A myth' };
const LANGS = [{ k: 'hinglish', l: 'Hinglish' }, { k: 'hi', l: 'हिन्दी' }, { k: 'bn', l: 'বাংলা' }, { k: 'ur', l: 'اردو' }, { k: 'en', l: 'English' }];

/**
 * Video scripts: one a week, a minute long, for the doctor to speak to camera. Humble and warm, in the words people use
 * here, never repeating an earlier topic. He approves it, records it, and the team marks where it went up.
 */
export function BrandScripts({ toast }: { toast: (m: string) => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<ScriptsRes>('/api/v1/brand/scripts'), []);
  const [open, setOpen] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);

  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={520} />;
  if (!data) return null;
  const item = open ? data.items.find((s) => s.id === open) : null;
  if (item || adding) {
    return <ScriptEditor key={item?.id ?? 'new'} item={item ?? null} res={data} toast={toast} reload={reload}
      onBack={() => { setOpen(null); setAdding(false); void reload(); }} onSaved={(id) => { setAdding(false); setOpen(id); void reload(); }} />;
  }
  const done = data.items.filter((s) => s.status === 'out' || s.status === 'recorded').length;
  const views = data.items.reduce((a, s) => a + s.views, 0);
  return (
    <div className="bs-stack">
      <section className="crm-kpis">
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">This week</span><span className="crm-kpi-value">{data.items.filter((s) => s.week === data.thisWeek && s.status !== 'skipped').length}<span className="crm-kpi-unit">script</span></span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Waiting for him</span><span className="crm-kpi-value">{data.items.filter((s) => s.status === 'waiting').length}</span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Recorded</span><span className="crm-kpi-value">{done}</span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Video views</span><span className="crm-kpi-value">{views.toLocaleString('en-IN')}</span></div>
      </section>
      <div className="crm-card-head">
        <h2 className="crm-h" style={{ margin: 0 }}>Scripts</h2>
        <span style={{ flex: 1 }} />
        {data.canEdit && <button type="button" className="crm-btn is-sm" onClick={() => setAdding(true)}><Plus size={15} aria-hidden /> New script</button>}
      </div>
      {data.items.length === 0 && <Empty title="No scripts yet">One a week, a minute long, for the doctor to speak. Press New script, or ask Claude to write this week&apos;s.</Empty>}
      <div className="bs-week-list">
        {data.items.map((s) => {
          const st = PLAN_STATUS[s.status] ?? PLAN_STATUS.draft;
          return (
            <button key={s.id} type="button" className="bs-week-item crm-card" onClick={() => setOpen(s.id)}>
              <span className="bs-week-day">{dayLabel(s.day)}<br /><span className="crm-sub">{weekLabel(s.week)}</span></span>
              <span className="bs-week-main">
                <strong>{s.topic}</strong>
                <span className="crm-sub">“{s.hook}”</span>
                <span className="bs-plat-row">
                  {data.platforms.map((p) => <span key={p} className={`bs-plat ${s.marks.some((m) => m.platform === p) ? 'is-done' : ''}`}>{s.marks.some((m) => m.platform === p) && <Check size={11} aria-hidden />}{PLAT[p]}</span>)}
                </span>
              </span>
              <span className="bs-week-side">
                <Pill tone={st.tone}>{st.l}</Pill>
                <span className="crm-sub">{s.seconds} sec{THEME[s.theme] ? ` · ${THEME[s.theme]}` : ''}</span>
                {s.similar.length > 0 && <span className="crm-sub bs-over">Close to an earlier one</span>}
              </span>
            </button>
          );
        })}
      </div>
    </div>
  );
}

function ScriptEditor({ item, res, toast, onBack, onSaved, reload }: {
  item: Script | null; res: ScriptsRes; toast: (m: string) => void; onBack: () => void; onSaved: (id: string) => void; reload: () => Promise<void>;
}) {
  const [f, setF] = useState(() => ({
    day: item?.day ?? res.thisWeek, topic: item?.topic ?? '', theme: item?.theme ?? '', lang: item?.lang ?? 'hinglish', hook: item?.hook ?? '',
    script: item?.script ?? '', close: item?.close ?? '', screen: item?.screen ?? '', caption: item?.caption ?? '', tags: (item?.tags ?? []).join(' '),
  }));
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState<string | null>(null);
  const [note, setNote] = useState('');
  const [teleprompter, setTeleprompter] = useState(false);
  const [similar, setSimilar] = useState<Similar[]>(item?.similar ?? []);
  const [copyToast, copy] = useCopy(toast);
  const status = item?.status ?? 'draft';
  const editable = res.canEdit && ['draft', 'waiting', 'sent_back'].includes(status);
  const words = useMemo(() => `${f.hook} ${f.script} ${f.close}`.split(/\s+/).filter(Boolean).length, [f.hook, f.script, f.close]);
  const secs = Math.round(words * 60 / 140);
  const set = (k: keyof typeof f, v: string) => { setF((x) => ({ ...x, [k]: v })); setDirty(true); };

  const saveIt = async (submit = false) => {
    setBusy(submit ? 'submit' : 'save');
    const b = { ...f, tags: f.tags.split(/[\s,]+/).map((t) => t.replace(/^#/, '')).filter(Boolean), submit };
    try {
      const r = item ? await crm.put<{ id: string; similar: Similar[] }>(`/api/v1/brand/scripts/${item.id}`, b) : await crm.post<{ id: string; similar: Similar[] }>('/api/v1/brand/scripts', b);
      setSimilar(r.similar); setDirty(false);
      toast(submit ? 'Sent to the doctor for approval.' : 'Saved.');
      if (!item) onSaved(r.id); else await reload();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };
  const step = async (path: string, payload: unknown, msg: string) => {
    if (!item) return;
    setBusy(path);
    try { await crm.post(`/api/v1/brand/scripts/${item.id}/${path}`, payload); toast(msg); await reload(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const st = PLAN_STATUS[status] ?? PLAN_STATUS.draft;
  const full = [f.hook, f.script, f.close].filter((x) => x.trim()).join('\n\n');
  return (
    <div className="bs-write">
      <div className="bs-write-top">
        <button type="button" className="crm-btn is-ghost is-sm" onClick={onBack}>← All scripts</button>
        <Pill tone={st.tone}>{st.l}</Pill>
        <span className={`crm-sub ${secs > 65 ? 'bs-over' : ''}`}>{words} words · about {secs} seconds spoken</span>
        {item?.approvedBy && <span className="crm-sub">Approved by {item.approvedBy}</span>}
      </div>
      {item?.note && status === 'sent_back' && <div className="bs-banner"><span><strong>The doctor&apos;s note:</strong> {item.note}</span></div>}
      {similar.length > 0 && <div className="bs-banner"><span><strong>Close to earlier ones:</strong> {similar.map((s) => `${s.topic} (${s.kind === 'video' ? 'video' : 'post'}, ${dayLabel(s.day)})`).join('; ')}. Change the angle or the hook so it doesn&apos;t repeat.</span></div>}
      {item && item.flags.length > 0 && <ul className="bs-flags">{item.flags.map((x, k) => <li key={k}><strong>Change:</strong> “{x.text}” <span className="crm-sub">{x.why}</span></li>)}</ul>}

      {teleprompter ? (
        <section className="crm-card bs-prompter" lang={f.lang === 'hi' ? 'hi' : f.lang === 'bn' ? 'bn' : f.lang === 'ur' ? 'ur' : 'en'} dir={f.lang === 'ur' ? 'rtl' : undefined}>
          <button type="button" className="crm-btn is-ghost is-sm" onClick={() => setTeleprompter(false)}>Close</button>
          {full.split(/\n\s*\n/).map((p, k) => <p key={k}>{p}</p>)}
        </section>
      ) : (
        <div className="bs-split">
          <div className="bs-main">
            <section className="crm-card bs-form">
              <div className="bs-form-row">
                <label className="crm-field">Recording day<input className="crm-input" type="date" value={f.day} disabled={!editable} onChange={(e) => set('day', e.target.value)} /></label>
                <label className="crm-field">Spoken in<select className="crm-select" value={f.lang} disabled={!editable} onChange={(e) => set('lang', e.target.value)}>{LANGS.map((l) => <option key={l.k} value={l.k}>{l.l}</option>)}</select></label>
                <label className="crm-field">Feeling<select className="crm-select" value={f.theme} disabled={!editable} onChange={(e) => set('theme', e.target.value)}><option value="">Pick one</option>{res.themes.map((t) => <option key={t} value={t}>{THEME[t] ?? t}</option>)}</select></label>
              </div>
              <label className="crm-field">What it is about<input className="crm-input" value={f.topic} disabled={!editable} onChange={(e) => set('topic', e.target.value)} /></label>
              <label className="crm-field">Hook: the first 3 seconds<textarea className="crm-textarea" rows={2} value={f.hook} disabled={!editable} onChange={(e) => set('hook', e.target.value)} /></label>
              <label className="crm-field">What he says<textarea className="crm-textarea" rows={9} value={f.script} disabled={!editable} onChange={(e) => set('script', e.target.value)} /></label>
              <label className="crm-field">Close: the last line and the next step<textarea className="crm-textarea" rows={2} value={f.close} disabled={!editable} onChange={(e) => set('close', e.target.value)} /></label>
              <label className="crm-field">On screen, and what to show while he speaks<textarea className="crm-textarea" rows={3} value={f.screen} disabled={!editable} onChange={(e) => set('screen', e.target.value)} /></label>
              <label className="crm-field">Caption<textarea className="crm-textarea" rows={4} value={f.caption} disabled={!editable} onChange={(e) => set('caption', e.target.value)} /></label>
              <label className="crm-field">Hashtags<input className="crm-input" value={f.tags} disabled={!editable} onChange={(e) => set('tags', e.target.value)} placeholder="PurniaHealth Seemanchal KidneyStone" /></label>
            </section>
          </div>
          <aside className="bs-side">
            <section className="crm-card bs-stack" style={{ gap: 10 }}>
              <button type="button" className="crm-btn is-secondary" disabled={!full} onClick={() => setTeleprompter(true)}><Clapperboard size={15} aria-hidden /> Read as teleprompter</button>
              <button type="button" className="crm-btn is-secondary" disabled={!full} onClick={() => void copy(full, 'Script')}>Copy script</button>
              {f.caption && <button type="button" className="crm-btn is-secondary" onClick={() => void copy(`${f.caption}\n\n${f.tags.split(/[\s,]+/).filter(Boolean).map((t) => `#${t.replace(/^#/, '')}`).join(' ')}`, 'Caption')}>Copy caption</button>}
              {editable && <button type="button" className="crm-btn is-secondary" disabled={!!busy || (!dirty && !!item)} onClick={() => void saveIt(false)}>{busy === 'save' ? 'Saving…' : 'Save'}</button>}
              {editable && status !== 'waiting' && <button type="button" className="crm-btn" disabled={!!busy} onClick={() => void saveIt(true)}><Send size={15} aria-hidden /> Send for approval</button>}
              {item && status === 'waiting' && res.canApprove && (
                <>
                  <button type="button" className="crm-btn" disabled={!!busy || dirty} onClick={() => void step('approve', {}, 'Approved. Record it when ready.')}><Check size={15} aria-hidden /> Approve this script</button>
                  <textarea className="crm-textarea" rows={2} value={note} onChange={(e) => setNote(e.target.value)} placeholder="What to change, to send it back" />
                  <button type="button" className="crm-btn is-secondary" disabled={!!busy || !note.trim()} onClick={() => void step('send-back', { note }, 'Sent back with your note.')}>Send back</button>
                </>
              )}
              {item && status === 'approved' && res.canEdit && <button type="button" className="crm-btn" disabled={!!busy} onClick={() => void step('recorded', {}, 'Marked recorded. Mark each platform as it goes up.')}><Video size={15} aria-hidden /> He recorded it</button>}
              {item && status === 'approved' && res.canEdit && <button type="button" className="crm-btn is-ghost" disabled={!!busy} onClick={() => void step('reopen', {}, 'Back to draft.')}><RotateCcw size={15} aria-hidden /> Reopen to change</button>}
              {item && ['draft', 'sent_back', 'waiting'].includes(status) && res.canEdit && <button type="button" className="crm-btn is-ghost" disabled={!!busy} onClick={() => void step('skip', {}, 'Set aside.')}><SkipForward size={15} aria-hidden /> Set aside</button>}
            </section>
            {item && ['approved', 'recorded', 'out'].includes(status) && res.canEdit && (
              <section className="crm-card bs-stack" style={{ gap: 10 }}>
                <h3 className="bs-title">Where the video went up</h3>
                {res.platforms.map((p) => <VideoMark key={p} item={item} platform={p} toast={toast} reload={reload} />)}
              </section>
            )}
          </aside>
        </div>
      )}
      {copyToast}
    </div>
  );
}

function VideoMark({ item, platform, toast, reload }: { item: Script; platform: string; toast: (m: string) => void; reload: () => Promise<void> }) {
  const mark = item.marks.find((m) => m.platform === platform);
  const [m, setM] = useState({ url: mark?.url ?? '', views: mark?.views?.toString() ?? '', likes: mark?.likes?.toString() ?? '' });
  const [busy, setBusy] = useState(false);
  const num = (s: string) => (s.trim() === '' ? undefined : Math.max(0, parseInt(s, 10) || 0));
  const go = async () => {
    setBusy(true);
    try { await crm.post(`/api/v1/brand/scripts/${item.id}/mark`, { platform, url: m.url || undefined, views: num(m.views), likes: num(m.likes) }); toast('Marked.'); await reload(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <div className="bs-mark">
      <strong className="bs-mark-name">{PLAT[platform]}</strong>
      {mark ? <Pill tone="ok">Posted</Pill> : <Pill tone="neutral">Not yet</Pill>}
      <input className="crm-input" placeholder="Link" value={m.url} onChange={(e) => setM({ ...m, url: e.target.value })} />
      <input className="crm-input bs-num" inputMode="numeric" placeholder="Views" value={m.views} onChange={(e) => setM({ ...m, views: e.target.value })} />
      <input className="crm-input bs-num" inputMode="numeric" placeholder="Likes" value={m.likes} onChange={(e) => setM({ ...m, likes: e.target.value })} />
      <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void go()}>{mark ? 'Update' : 'Mark posted'}</button>
    </div>
  );
}
