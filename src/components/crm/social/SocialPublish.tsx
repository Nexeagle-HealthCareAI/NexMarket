'use client';

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  AlertTriangle, CalendarClock, CheckCircle2, Clock, Copy, Download, ExternalLink, Hand, ImagePlus, Link2, PenLine, RefreshCw, RotateCcw, Send, Trash2, Undo2, X as XIcon, Zap,
} from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Pill, Skeleton, copyText, friendlyError } from '@/components/crm/ui';
import { Pager } from '@/components/crm/Pager';

export interface HubPlatform {
  key: string; label: string; canDirect: boolean; connected: boolean; account?: string | null; expiresAt?: string | null; maxChars: number;
  needsPicture: boolean; linkInText: boolean; hasTitle: boolean; placeLabel?: string | null; note: string;
}
interface Counts { drafts: number; scheduled: number; todo: number; failed: number }
interface PlatformsRes { platforms: HubPlatform[]; topics: string[]; keywordTopics: { id: string; name: string }[]; siteUrl?: string | null; whatsapp: boolean; counts: Counts }
interface Preview { text: string; length: number; max: number; problems: string[]; warnings: string[]; link?: string | null }
interface Target {
  id: string; platform: string; label: string; mode: 'direct' | 'assisted'; text?: string | null; title?: string | null; place?: string | null;
  status: 'draft' | 'queued' | 'posting' | 'todo' | 'posted' | 'failed' | 'skipped'; url?: string | null; error?: string | null; postedAt?: string | null;
  attempts: number; code?: string | null; codeFinal: boolean; preview: Preview; handUrl?: string | null;
}
interface HubPost {
  id: string; body: string; topic?: string | null; topicId?: string | null; linkTo: 'website' | 'whatsapp' | 'none'; pagePath?: string | null;
  picture?: { url: string; name?: string | null; type?: string | null } | null; scheduledAt?: string | null; status: 'draft' | 'scheduled' | 'sending' | 'sent';
  createdAt: string; updatedAt: string; targets: Target[];
}
interface ListRes { total: number; page: number; pageSize: number; items: HubPost[]; counts: Counts }

type View = 'write' | 'todo' | 'scheduled' | 'drafts' | 'sent';

/** Short marks for each platform, the same everywhere in Publish. */
export const MARK: Record<string, { short: string; color: string }> = {
  facebook: { short: 'f', color: '#1f5fd1' }, instagram: { short: 'IG', color: '#c1358a' }, gbp: { short: 'G', color: '#3b6fd8' },
  x: { short: 'X', color: '#111827' }, linkedin: { short: 'in', color: '#0a66c2' }, threads: { short: '@', color: '#1f2937' },
  telegram: { short: 'TG', color: '#2a8bc9' }, quora: { short: 'Q', color: '#a82400' }, reddit: { short: 'R', color: '#d93a00' },
  substack: { short: 'S', color: '#c2410c' }, sharechat: { short: 'SC', color: '#7c3aed' },
  snapchat: { short: 'SN', color: '#ca8a04' }, wachannel: { short: 'WC', color: '#15803d' },
  practo: { short: 'P', color: '#1d4ed8' }, justdial: { short: 'JD', color: '#ea580c' },
};
function Mark({ k, small }: { k: string; small?: boolean }) {
  const m = MARK[k] ?? { short: '•', color: '#6b7280' };
  return <span className={`pb-mark${small ? ' is-small' : ''}`} style={{ background: m.color }} aria-hidden>{m.short}</span>;
}

const istFmt = new Intl.DateTimeFormat('en-IN', { weekday: 'short', day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit', timeZone: 'Asia/Kolkata' });
const ist = (iso?: string | null) => (iso ? istFmt.format(new Date(iso)) : '');
/** A datetime-local value an hour from now, rounded to the next quarter hour. */
const soon = () => { const d = new Date(Date.now() + 3600e3); d.setMinutes(Math.ceil(d.getMinutes() / 15) * 15, 0, 0); return new Date(d.getTime() - d.getTimezoneOffset() * 60000).toISOString().slice(0, 16); };

/**
 * Social → Publish: write once, post to every platform. Facebook, Instagram, Google Business Profile, X, LinkedIn,
 * Threads and Telegram post themselves once connected; Quora, Reddit, Substack and ShareChat are prepared here and
 * posted by a person, who pastes the link back. Each post carries its own tracked link.
 */
export function SocialPublish({ isAdmin, onSetup, onChanged, toast }: { isAdmin: boolean; onSetup: () => void; onChanged: () => void; toast: (m: string) => void }) {
  const [meta, setMeta] = useState<PlatformsRes | null>(null);
  const [metaErr, setMetaErr] = useState<string | null>(null);
  const [view, setView] = useState<View>('write');
  const [editing, setEditing] = useState<string | null>(null);
  const [composerKey, setComposerKey] = useState(0);

  const loadMeta = useCallback(async () => {
    try { setMeta(await crm.get<PlatformsRes>('/api/v1/social/hub/platforms')); setMetaErr(null); } catch (e) { setMetaErr(friendlyError(e)); }
  }, []);
  useEffect(() => { const t = setTimeout(() => void loadMeta(), 0); return () => clearTimeout(t); }, [loadMeta]);

  if (metaErr && !meta) return <ErrorBox message={metaErr} onRetry={loadMeta} />;
  if (!meta) return <Skeleton h={560} />;
  const c = meta.counts;
  const changed = () => { void loadMeta(); onChanged(); };
  const open = (id: string | null) => { setEditing(id); setComposerKey((k) => k + 1); setView('write'); };

  const views: { key: View; label: string; n?: number; hot?: boolean }[] = [
    { key: 'write', label: editing ? 'Editing' : 'Write' },
    { key: 'todo', label: 'Waiting for you', n: c.todo + c.failed, hot: c.todo + c.failed > 0 },
    { key: 'scheduled', label: 'Scheduled', n: c.scheduled },
    { key: 'drafts', label: 'Drafts', n: c.drafts },
    { key: 'sent', label: 'Sent' },
  ];

  return (
    <div className="pb-page">
      <div className="pb-views" role="tablist" aria-label="Publish">
        {views.map((v) => (
          <button key={v.key} type="button" role="tab" aria-selected={view === v.key} className="pb-view" onClick={() => { if (v.key === 'write' && view !== 'write') open(null); else setView(v.key); }}>
            {v.label}{v.n ? <span className={`ld-tab-n${v.hot ? ' is-hot' : ''}`}>{v.n}</span> : null}
          </button>
        ))}
        <span className="pb-connected crm-sub">
          {meta.platforms.filter((p) => p.connected).length} of {meta.platforms.filter((p) => p.canDirect).length} platforms post by themselves
          {isAdmin && <> · <button type="button" className="wa-link" onClick={onSetup}>Connect more</button></>}
        </span>
      </div>

      {view === 'write' && (
        <Composer key={composerKey} meta={meta} postId={editing} toast={toast}
          onSent={(v) => { changed(); setEditing(null); setView(v); }}
          onClosed={() => { changed(); setEditing(null); setView('drafts'); }} />
      )}
      {view !== 'write' && <PostList view={view} meta={meta} toast={toast} onEdit={(id) => open(id)} onChanged={changed} />}
    </div>
  );
}

// ───────────────────────────── Writing ─────────────────────────────

interface Pick { on: boolean; mode: 'direct' | 'assisted'; own: boolean; text: string; title: string; place: string }

function Composer({ meta, postId, toast, onSent, onClosed }: {
  meta: PlatformsRes; postId: string | null; toast: (m: string) => void; onSent: (v: View) => void; onClosed: () => void;
}) {
  const startPicks = () => Object.fromEntries(meta.platforms.map((p) => [p.key, { on: p.canDirect && p.connected && !p.needsPicture, mode: p.canDirect && p.connected ? 'direct' : 'assisted', own: false, text: '', title: '', place: '' } as Pick]));
  const [post, setPost] = useState<HubPost | null>(null);
  const [loading, setLoading] = useState(!!postId);
  const [body, setBody] = useState('');
  const [topic, setTopic] = useState('');
  const [topicId, setTopicId] = useState('');
  const [linkTo, setLinkTo] = useState<'website' | 'whatsapp' | 'none'>(meta.siteUrl ? 'website' : meta.whatsapp ? 'whatsapp' : 'none');
  const [pagePath, setPagePath] = useState('');
  const [picks, setPicks] = useState<Record<string, Pick>>(startPicks);
  const [dirty, setDirty] = useState(false);
  const [saving, setSaving] = useState(false);
  const [saveErr, setSaveErr] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [scheduling, setScheduling] = useState(false);
  const [at, setAt] = useState(soon);
  const fileRef = useRef<HTMLInputElement>(null);
  const idRef = useRef<string | null>(postId);
  const seq = useRef(0);
  /** Counts edits, so a save that finishes after more typing doesn't mark the newer text as saved. */
  const edits = useRef(0);

  const fill = useCallback((p: HubPost) => {
    setBody(p.body); setTopic(p.topic ?? ''); setTopicId(p.topicId ?? ''); setLinkTo(p.linkTo); setPagePath(p.pagePath ?? '');
    setPicks(Object.fromEntries(meta.platforms.map((pl) => {
      const t = p.targets.find((x) => x.platform === pl.key);
      return [pl.key, { on: !!t, mode: t?.mode ?? (pl.canDirect && pl.connected ? 'direct' : 'assisted'), own: !!t?.text, text: t?.text ?? '', title: t?.title ?? '', place: t?.place ?? '' } as Pick];
    })));
  }, [meta.platforms]);

  useEffect(() => {
    if (!postId) return;
    let cancelled = false;
    crm.get<HubPost>(`/api/v1/social/hub/posts/${postId}`)
      .then((p) => { if (!cancelled) { setPost(p); fill(p); } })
      .catch((e) => { if (!cancelled) toast(friendlyError(e)); })
      .finally(() => { if (!cancelled) setLoading(false); });
    return () => { cancelled = true; };
  }, [postId, fill, toast]);

  const payload = useCallback(() => ({
    body, topic: topic || null, topicId: topicId || null, linkTo, pagePath: linkTo === 'website' ? pagePath : null,
    targets: meta.platforms.filter((p) => picks[p.key]?.on).map((p) => {
      const k = picks[p.key];
      return { platform: p.key, mode: k.mode, text: k.own ? k.text : null, title: k.title || null, place: k.place || null };
    }),
  }), [body, topic, topicId, linkTo, pagePath, picks, meta.platforms]);

  /** Saves the draft (made on the first save) and brings back each platform's final text. */
  const save = useCallback(async (): Promise<HubPost | null> => {
    const my = ++seq.current;
    const at = edits.current;
    setSaving(true);
    try {
      const p = idRef.current
        ? await crm.put<HubPost>(`/api/v1/social/hub/posts/${idRef.current}`, payload())
        : await crm.post<HubPost>('/api/v1/social/hub/posts', payload());
      idRef.current = p.id;
      if (my === seq.current) { setPost(p); setSaveErr(null); if (at === edits.current) setDirty(false); }
      return p;
    } catch (e) { setSaveErr(friendlyError(e)); return null; } finally { if (my === seq.current) setSaving(false); }
  }, [payload]);

  // Saves a moment after typing stops, so the previews show what each platform will get.
  useEffect(() => {
    if (!dirty || (!body.trim() && !idRef.current)) return;
    const t = setTimeout(() => void save(), 900);
    return () => clearTimeout(t);
  }, [dirty, body, save]);

  const touch = () => { edits.current += 1; setDirty(true); };
  const setPick = (k: string, ch: Partial<Pick>) => { setPicks((s) => ({ ...s, [k]: { ...s[k], ...ch } })); touch(); };

  const addPicture = async (file: File) => {
    setBusy('picture');
    try {
      const p = dirty || !idRef.current ? await save() : post;
      if (!p) return;
      const form = new FormData(); form.append('file', file, file.name);
      const r = await crm.upload<HubPost>(`/api/v1/social/hub/posts/${p.id}/picture`, form);
      setPost(r);
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); if (fileRef.current) fileRef.current.value = ''; }
  };
  const removePicture = async () => {
    if (!post) return;
    setBusy('picture');
    try { setPost(await crm.del<HubPost>(`/api/v1/social/hub/posts/${post.id}/picture`)); } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const chosen = meta.platforms.filter((p) => picks[p.key]?.on);
  const targets = post?.targets ?? [];
  const problems = targets.flatMap((t) => t.preview.problems.map((x) => `${t.label}: ${x}`));
  const fresh = !dirty && !saving && !!post;

  const send = async (when: 'now' | 'later') => {
    const p = dirty || !post ? await save() : post;
    if (!p) return;
    const issues = p.targets.flatMap((t) => t.preview.problems);
    if (issues.length) { toast('Fix the problems shown in red first.'); return; }
    const direct = p.targets.filter((t) => t.mode === 'direct').length;
    const hand = p.targets.length - direct;
    if (when === 'now' && !window.confirm(`Post now?\n\n${direct ? `${direct} platform${direct === 1 ? '' : 's'} will be posted straight away.` : ''}${hand ? `\n${hand} will wait in "Waiting for you" for someone to post by hand.` : ''}`)) return;
    setBusy(when);
    try {
      const r = await crm.post<HubPost>(`/api/v1/social/hub/posts/${p.id}/send`, when === 'later' ? { at: new Date(at).toISOString() } : {});
      if (r.status === 'scheduled') { toast(`Scheduled for ${ist(r.scheduledAt)}.`); onSent('scheduled'); return; }
      const ok = r.targets.filter((t) => t.status === 'posted').length;
      const failed = r.targets.filter((t) => t.status === 'failed').length;
      const todo = r.targets.filter((t) => t.status === 'todo').length;
      toast([ok ? `Posted on ${ok}` : '', failed ? `${failed} failed` : '', todo ? `${todo} to post by hand` : ''].filter(Boolean).join(' · ') || 'Sent.');
      onSent(failed || todo ? 'todo' : 'sent');
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const close = async () => {
    if (dirty && (body.trim() || idRef.current)) { const p = await save(); if (!p) return; }
    if (idRef.current) toast('Saved in Drafts.');
    onClosed();
  };

  if (loading) return <Skeleton h={560} />;
  const hasId = !!(post?.id ?? postId);
  const direct = meta.platforms.filter((p) => p.canDirect);
  const hand = meta.platforms.filter((p) => !p.canDirect);
  const strictest = chosen.filter((p) => !picks[p.key].own).sort((a, b) => a.maxChars - b.maxChars)[0];
  const bodyLen = [...body].length;

  return (
    <div className="pb-compose">
      <section className="crm-card pb-write">
        <div className="pb-write-head">
          <h2 className="crm-h2">{post?.status === 'scheduled' ? `Scheduled for ${ist(post.scheduledAt)}` : hasId ? 'Draft' : 'New post'}</h2>
          <span className="crm-sub pb-save" aria-live="polite">
            {saveErr ? <span className="wa-err"><AlertTriangle size={13} aria-hidden /> {saveErr}</span> : saving ? 'Saving…' : hasId && !dirty ? 'Saved' : ''}
          </span>
        </div>

        <label className="wa-field">
          <span className="wa-label">What to say</span>
          <textarea className="crm-input pb-text" rows={7} value={body} onChange={(e) => { setBody(e.target.value); touch(); }}
            placeholder="Write it once. Hindi, English or both. Each platform gets its own tracked link added at the end." />
          <span className="wa-hint">
            {bodyLen.toLocaleString('en-IN')} characters{strictest && bodyLen > strictest.maxChars * 0.8 ? ` · ${strictest.label} takes ${strictest.maxChars.toLocaleString('en-IN')} with the link` : ''}
          </span>
        </label>

        <div className="pb-pic">
          {post?.picture ? (
            <div className="pb-pic-on">
              {/* eslint-disable-next-line @next/next/no-img-element */}
              <img src={post.picture.url} alt="The post's picture" />
              <div>
                <strong>{post.picture.name}</strong>
                <span className="crm-sub">{post.picture.type === 'image/png' ? 'PNG (Instagram needs JPG)' : 'JPG'}</span>
                <div className="so-bar">
                  <button type="button" className="crm-btn is-secondary is-sm" disabled={!!busy} onClick={() => fileRef.current?.click()}><ImagePlus size={15} aria-hidden /> Change</button>
                  <button type="button" className="crm-btn is-secondary is-sm" disabled={!!busy} onClick={() => void removePicture()}><Trash2 size={15} aria-hidden /> Remove</button>
                </div>
              </div>
            </div>
          ) : (
            <button type="button" className="pb-pic-add" disabled={!!busy || (!body.trim() && !hasId)} onClick={() => fileRef.current?.click()}>
              <ImagePlus size={18} aria-hidden /> {busy === 'picture' ? 'Adding…' : 'Add a picture'} <span className="crm-sub">JPG or PNG, up to 8 MB. Instagram needs one.</span>
            </button>
          )}
          <input ref={fileRef} type="file" accept="image/jpeg,image/png" hidden onChange={(e) => { const f = e.target.files?.[0]; if (f) void addPicture(f); }} />
        </div>

        <div className="wa-grid">
          <label className="wa-field">
            <span className="wa-label">Topic</span>
            <select className="crm-select" value={topic} onChange={(e) => { setTopic(e.target.value); touch(); }}>
              <option value="">Pick one (for All posts)</option>
              {meta.topics.map((t) => <option key={t} value={t}>{t}</option>)}
            </select>
          </label>
          {meta.keywordTopics.length > 0 && (
            <label className="wa-field">
              <span className="wa-label">Keyword topic</span>
              <select className="crm-select" value={topicId} onChange={(e) => { setTopicId(e.target.value); touch(); }}>
                <option value="">None</option>
                {meta.keywordTopics.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
              </select>
              <span className="wa-hint">Leads from this post count for it in Keywords.</span>
            </label>
          )}
          <div className="wa-field">
            <span className="wa-label">The link opens</span>
            <div className="pb-seg" role="radiogroup" aria-label="The link opens">
              {(['website', 'whatsapp', 'none'] as const).map((k) => (
                <button key={k} type="button" role="radio" aria-checked={linkTo === k} className="pb-seg-btn" disabled={k === 'website' && !meta.siteUrl}
                  onClick={() => { setLinkTo(k); touch(); }}>{k === 'website' ? 'Website' : k === 'whatsapp' ? 'WhatsApp' : 'No link'}</button>
              ))}
            </div>
            {linkTo === 'website' && (
              <input className="crm-input" style={{ marginTop: 8 }} value={pagePath} onChange={(e) => { setPagePath(e.target.value); touch(); }}
                placeholder={`Page, e.g. /urology (empty: ${meta.siteUrl?.replace(/^https?:\/\//, '') ?? 'home page'})`} aria-label="Website page" />
            )}
            <span className="wa-hint">
              {linkTo === 'none' ? 'Leads from this post can\'t be counted without a link.' : 'Each platform gets its own code, so Lead sources shows which one brought each patient.'}
            </span>
          </div>
        </div>

        <div className="pb-where">
          <span className="wa-label">Post it on</span>
          <div className="pb-chips">
            {direct.map((p) => <Chip key={p.key} p={p} on={!!picks[p.key]?.on} onToggle={() => setPick(p.key, { on: !picks[p.key].on })} />)}
          </div>
          <span className="wa-label" style={{ marginTop: 6 }}>Post it by hand</span>
          <div className="pb-chips">
            {hand.map((p) => <Chip key={p.key} p={p} on={!!picks[p.key]?.on} onToggle={() => setPick(p.key, { on: !picks[p.key].on })} />)}
          </div>
        </div>
      </section>

      <section className="pb-previews" aria-label="What each platform gets">
        {chosen.length === 0 && <Empty title="Pick where to post">Tap the platforms on the left. Connected ones post by themselves; the rest are prepared for you to post.</Empty>}
        {chosen.map((p) => {
          const k = picks[p.key];
          const t = targets.find((x) => x.platform === p.key);
          return (
            <article key={p.key} className={`crm-card pb-prev${t?.preview.problems.length ? ' is-bad' : ''}`}>
              <header className="pb-prev-head">
                <Mark k={p.key} />
                <div style={{ flex: 1, minWidth: 0 }}>
                  <strong>{p.label}</strong>
                  <span className="crm-cell-sub" style={{ display: 'block' }}>{p.account ?? (p.canDirect ? 'Not connected' : 'Posted by hand')}</span>
                </div>
                {p.canDirect && p.connected ? (
                  <div className="pb-seg is-sm" role="radiogroup" aria-label={`How ${p.label} is posted`}>
                    <button type="button" role="radio" aria-checked={k.mode === 'direct'} className="pb-seg-btn" onClick={() => setPick(p.key, { mode: 'direct' })}><Zap size={13} aria-hidden /> Itself</button>
                    <button type="button" role="radio" aria-checked={k.mode === 'assisted'} className="pb-seg-btn" onClick={() => setPick(p.key, { mode: 'assisted' })}><Hand size={13} aria-hidden /> By hand</button>
                  </div>
                ) : <Pill tone={p.canDirect ? 'warn' : 'neutral'}>{p.canDirect ? 'By hand until connected' : 'By hand'}</Pill>}
              </header>

              {(p.hasTitle || p.placeLabel) && (
                <div className="pb-prev-fields">
                  {p.hasTitle && <input className="crm-input" value={k.title} onChange={(e) => setPick(p.key, { title: e.target.value })} placeholder="Title" aria-label={`${p.label} title`} maxLength={300} />}
                  {p.placeLabel && <input className="crm-input" value={k.place} onChange={(e) => setPick(p.key, { place: e.target.value })}
                    placeholder={p.key === 'reddit' ? 'r/…' : p.key === 'substack' ? 'yourname.substack.com' : 'https://www.quora.com/…'} aria-label={p.placeLabel} />}
                </div>
              )}

              {k.own ? (
                <label className="wa-field">
                  <span className="wa-label">Text for {p.label} only</span>
                  <textarea className="crm-input" rows={5} value={k.text} onChange={(e) => setPick(p.key, { text: e.target.value })} />
                  <button type="button" className="wa-link" style={{ alignSelf: 'flex-start' }} onClick={() => setPick(p.key, { own: false, text: '' })}><Undo2 size={13} aria-hidden /> Use the main text</button>
                </label>
              ) : null}

              {t ? (
                <>
                  <div className="pb-prev-text">{t.preview.text || <span className="crm-sub">Nothing yet.</span>}</div>
                  <div className="pb-prev-foot">
                    <span className={t.preview.length > t.preview.max ? 'wa-err' : 'crm-sub'}>{t.preview.length.toLocaleString('en-IN')} / {t.preview.max.toLocaleString('en-IN')}</span>
                    {t.code && <span className="crm-sub"><Link2 size={12} aria-hidden /> {t.code}{t.codeFinal ? '' : ' (about)'}</span>}
                    {!k.own && <button type="button" className="wa-link" onClick={() => setPick(p.key, { own: true, text: body })}><PenLine size={13} aria-hidden /> Change it for {p.label}</button>}
                  </div>
                  {!fresh ? null : t.preview.problems.map((x) => <div key={x} className="wa-err"><AlertTriangle size={13} aria-hidden /> {x}</div>)}
                  {fresh && t.preview.warnings.map((x) => <div key={x} className="wa-wait"><AlertTriangle size={13} aria-hidden /> {x}</div>)}
                </>
              ) : <span className="crm-sub">{saving ? 'Preparing…' : 'Write something to see it here.'}</span>}
              <p className="crm-sub pb-note">{p.note}</p>
            </article>
          );
        })}
      </section>

      <div className="crm-card pb-actions">
        {scheduling ? (
          <>
            <label className="wa-field" style={{ minWidth: 220 }}>
              <span className="wa-label">Post on</span>
              <input type="datetime-local" className="crm-input" value={at} onChange={(e) => setAt(e.target.value)} />
            </label>
            <button type="button" className="crm-btn" disabled={!!busy || chosen.length === 0 || !body.trim()} onClick={() => void send('later')}><CalendarClock size={16} aria-hidden /> {busy === 'later' ? 'Scheduling…' : 'Schedule'}</button>
            <button type="button" className="crm-btn is-secondary" onClick={() => setScheduling(false)}>Cancel</button>
          </>
        ) : (
          <>
            <button type="button" className="crm-btn" disabled={!!busy || chosen.length === 0 || !body.trim() || (fresh && problems.length > 0)} onClick={() => void send('now')}>
              <Send size={16} aria-hidden /> {busy === 'now' ? 'Posting…' : 'Post now'}
            </button>
            <button type="button" className="crm-btn is-secondary" disabled={!!busy || chosen.length === 0 || !body.trim()} onClick={() => setScheduling(true)}><Clock size={16} aria-hidden /> Schedule…</button>
            <button type="button" className="crm-btn is-secondary" disabled={!!busy} onClick={() => void close()}>{hasId ? 'Save and close' : 'Close'}</button>
          </>
        )}
        <span className="crm-sub" style={{ marginLeft: 'auto' }}>
          {fresh && problems.length > 0 ? <span className="wa-err"><AlertTriangle size={13} aria-hidden /> {problems.length} problem{problems.length === 1 ? '' : 's'} to fix</span>
            : chosen.length ? `${chosen.length} platform${chosen.length === 1 ? '' : 's'}` : ''}
        </span>
      </div>
    </div>
  );
}

function Chip({ p, on, onToggle }: { p: HubPlatform; on: boolean; onToggle: () => void }) {
  return (
    <button type="button" className="pb-chip" aria-pressed={on} onClick={onToggle} title={p.note}>
      <Mark k={p.key} small />
      <span>{p.label}</span>
      {p.canDirect && !p.connected && <span className="pb-chip-off">not connected</span>}
    </button>
  );
}

// ───────────────────────────── Lists ─────────────────────────────

function PostList({ view, meta, toast, onEdit, onChanged }: { view: Exclude<View, 'write'>; meta: PlatformsRes; toast: (m: string) => void; onEdit: (id: string) => void; onChanged: () => void }) {
  const [page, setPage] = useState(1);
  const [data, setData] = useState<ListRes | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const load = useCallback(async () => {
    try { setData(await crm.get<ListRes>(`/api/v1/social/hub/posts?view=${view}&page=${page}`)); setErr(null); } catch (e) { setErr(friendlyError(e)); }
  }, [view, page]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  if (err && !data) return <ErrorBox message={err} onRetry={load} />;
  if (!data) return <Skeleton h={420} />;
  const replace = (p: HubPost) => { setData((d) => (d ? { ...d, items: d.items.map((x) => (x.id === p.id ? p : x)) } : d)); onChanged(); };
  const drop = (id: string) => { setData((d) => (d ? { ...d, items: d.items.filter((x) => x.id !== id), total: d.total - 1 } : d)); onChanged(); };

  if (data.items.length === 0) {
    const msg: Record<typeof view, [string, string]> = {
      todo: ['Nothing waiting', 'Posts to put up by hand, and any that failed, show here.'],
      scheduled: ['Nothing scheduled', 'Pick Schedule when writing a post to send it later.'],
      drafts: ['No drafts', 'Posts you start and close are kept here.'],
      sent: ['Nothing sent yet', 'Posts appear here once they go out, with a link to each.'],
    };
    return <Empty title={msg[view][0]}>{msg[view][1]}</Empty>;
  }
  return (
    <div className="pb-list">
      {data.items.map((p) => <PostCard key={p.id} post={p} meta={meta} toast={toast} onEdit={onEdit} onChange={replace} onDrop={drop} focusTodo={view === 'todo'} />)}
      <Pager page={data.page} pages={Math.max(1, Math.ceil(data.total / data.pageSize))} size={data.pageSize} total={data.total} onPage={setPage} noun="posts" compact />
    </div>
  );
}

const STATUS: Record<Target['status'], { label: string; tone: 'ok' | 'warn' | 'bad' | 'neutral' | 'info' }> = {
  draft: { label: 'Draft', tone: 'neutral' }, queued: { label: 'Waiting to post', tone: 'info' }, posting: { label: 'Posting…', tone: 'info' },
  todo: { label: 'Post by hand', tone: 'warn' }, posted: { label: 'Posted', tone: 'ok' }, failed: { label: 'Failed', tone: 'bad' }, skipped: { label: 'Left out', tone: 'neutral' },
};

function PostCard({ post, meta, toast, onEdit, onChange, onDrop, focusTodo }: {
  post: HubPost; meta: PlatformsRes; toast: (m: string) => void; onEdit: (id: string) => void; onChange: (p: HubPost) => void; onDrop: (id: string) => void; focusTodo: boolean;
}) {
  const [busy, setBusy] = useState(false);
  const act = async (fn: () => Promise<HubPost | { ok: boolean }>, done?: string) => {
    setBusy(true);
    try { const r = await fn(); if ('targets' in r) onChange(r); if (done) toast(done); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const del = async () => {
    if (!window.confirm('Delete this post? Nothing has gone out from it.')) return;
    setBusy(true);
    try { await crm.del(`/api/v1/social/hub/posts/${post.id}`); onDrop(post.id); toast('Deleted.'); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const posted = post.targets.filter((t) => t.status === 'posted').length;
  const shown = useMemo(() => (focusTodo ? [...post.targets].sort((a, b) => Number(!(a.status === 'todo' || a.status === 'failed')) - Number(!(b.status === 'todo' || b.status === 'failed'))) : post.targets), [post.targets, focusTodo]);

  return (
    <article className="crm-card pb-card">
      <header className="pb-card-head">
        {post.picture && (
          // eslint-disable-next-line @next/next/no-img-element
          <img className="pb-thumb" src={post.picture.url} alt="" />
        )}
        <div style={{ flex: 1, minWidth: 0 }}>
          <p className="pb-card-text">{post.body || <span className="crm-sub">No text</span>}</p>
          <span className="crm-sub">
            {post.status === 'sent' ? `Sent ${ist(post.scheduledAt)} · ${posted} of ${post.targets.length} posted`
              : post.status === 'scheduled' ? `Goes out ${ist(post.scheduledAt)}`
                : post.status === 'sending' ? 'Going out now' : `Draft · changed ${ist(post.updatedAt)}`}
            {post.topic ? ` · ${post.topic}` : ''}
          </span>
        </div>
        <div className="so-bar">
          {(post.status === 'draft' || post.status === 'scheduled') && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => onEdit(post.id)}><PenLine size={15} aria-hidden /> Edit</button>}
          {post.status === 'scheduled' && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void act(() => crm.post<HubPost>(`/api/v1/social/hub/posts/${post.id}/unschedule`), 'Moved to Drafts.')}><Undo2 size={15} aria-hidden /> Unschedule</button>}
          {post.status !== 'sending' && posted === 0 && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void del()} aria-label="Delete"><Trash2 size={15} aria-hidden /></button>}
        </div>
      </header>
      <ul className="pb-targets">
        {shown.map((t) => <TargetRow key={t.id} t={t} post={post} meta={meta} busy={busy} act={act} toast={toast} />)}
      </ul>
    </article>
  );
}

function TargetRow({ t, post, meta, busy, act, toast }: {
  t: Target; post: HubPost; meta: PlatformsRes; busy: boolean; act: (fn: () => Promise<HubPost>, done?: string) => Promise<void>; toast: (m: string) => void;
}) {
  const [url, setUrl] = useState('');
  const st = STATUS[t.status];
  const p = meta.platforms.find((x) => x.key === t.platform);
  const waiting = t.status === 'todo' || (t.status === 'failed' && t.mode === 'assisted');
  const copy = async (text: string, what: string) => toast((await copyText(text)) ? `${what} copied.` : 'Copy blocked by the browser. Select and copy it instead.');
  const api = (path: string, body?: unknown) => () => crm.post<HubPost>(`/api/v1/social/hub/targets/${t.id}/${path}`, body ?? {});

  return (
    <li className={`pb-target${waiting ? ' is-waiting' : ''}`}>
      <div className="pb-target-head">
        <Mark k={t.platform} small />
        <strong>{t.label}</strong>
        <Pill tone={st.tone} dot>{st.label}</Pill>
        {t.code && <span className="crm-sub"><Link2 size={12} aria-hidden /> {t.code}</span>}
        {t.status === 'posted' && (
          <span className="pb-target-end">
            <span className="crm-sub">{ist(t.postedAt)}</span>
            {t.url && <a className="wa-link" href={t.url} target="_blank" rel="noreferrer"><ExternalLink size={13} aria-hidden /> View</a>}
          </span>
        )}
        {t.status === 'skipped' && <span className="pb-target-end"><button type="button" className="wa-link" disabled={busy} onClick={() => void act(api('reopen'))}><RotateCcw size={13} aria-hidden /> Put back</button></span>}
      </div>

      {t.status === 'failed' && t.mode === 'direct' && (
        <div className="pb-target-body">
          <span className="wa-err"><AlertTriangle size={14} aria-hidden /> {t.error}</span>
          <div className="so-bar">
            <button type="button" className="crm-btn is-sm" disabled={busy} onClick={() => void act(api('retry'))}><RefreshCw size={15} aria-hidden /> Try again</button>
            <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void act(api('by-hand'))}><Hand size={15} aria-hidden /> Post it by hand</button>
            <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void act(api('skip'))}><XIcon size={15} aria-hidden /> Leave out</button>
          </div>
        </div>
      )}

      {waiting && (
        <div className="pb-target-body">
          <ol className="pb-steps">
            <li>
              <div className="so-bar">
                <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(t.preview.text, 'Text')}><Copy size={15} aria-hidden /> Copy text</button>
                {t.title && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(t.title!, 'Title')}><Copy size={15} aria-hidden /> Copy title</button>}
                {post.picture && <a className="crm-btn is-secondary is-sm" href={post.picture.url} download={post.picture.name ?? 'picture.jpg'} target="_blank" rel="noreferrer"><Download size={15} aria-hidden /> Picture</a>}
                {t.handUrl && <a className="crm-btn is-sm" href={t.handUrl} target="_blank" rel="noreferrer"><ExternalLink size={15} aria-hidden /> Open {t.label}</a>}
              </div>
              <span className="crm-sub">{p?.note}</span>
            </li>
            <li>
              <div className="wa-copy" style={{ maxWidth: 620 }}>
                <input className="crm-input" value={url} onChange={(e) => setUrl(e.target.value)} placeholder={`Once posted, paste the ${t.label} link here`} aria-label={`${t.label} post link`} inputMode="url" />
                <button type="button" className="crm-btn is-sm" disabled={busy || !url.trim()} onClick={() => void act(api('done', { url }), 'Marked posted.')}><CheckCircle2 size={15} aria-hidden /> Mark posted</button>
              </div>
            </li>
          </ol>
          <button type="button" className="wa-link" disabled={busy} onClick={() => void act(api('skip'))}><XIcon size={13} aria-hidden /> Leave {t.label} out</button>
        </div>
      )}
    </li>
  );
}
