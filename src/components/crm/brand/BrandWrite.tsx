'use client';

import { useCallback, useEffect, useRef, useState } from 'react';
import Link from 'next/link';
import { AlertTriangle, ArrowLeft, CheckCircle2, Languages, ShieldCheck, Sparkles } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Pill, Skeleton, friendlyError } from '@/components/crm/ui';
import { type Answer, type AnswerRes, type Channel } from './shared';

const LANGS = [
  { key: 'en', label: 'English' }, { key: 'hi', label: 'Hindi' }, { key: 'bn', label: 'Bengali' }, { key: 'ur', label: 'Urdu' },
] as const;
type Lang = typeof LANGS[number]['key'];

/**
 * One answer, written once: the title for his website, the full answer (with Hindi, Bengali and Urdu copies), and a
 * version for each channel. Saves by itself; "Send for approval" puts it in front of the doctor.
 */
export function BrandWrite({ answerId, toast, onBack, onSent }: { answerId: string | null; toast: (m: string) => void; onBack: () => void; onSent: () => void }) {
  const [res, setRes] = useState<AnswerRes | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [title, setTitle] = useState('');
  const [body, setBody] = useState('');
  const [bodies, setBodies] = useState<Answer['bodies']>({});
  const [chans, setChans] = useState<Channel[]>([]);
  const [lang, setLang] = useState<Lang>('en');
  const [ch, setCh] = useState('linkedin');
  const [dirty, setDirty] = useState(false);
  const [saving, setSaving] = useState(false);
  const [busy, setBusy] = useState<string | null>(null);
  const [notes, setNotes] = useState('');
  const version = useRef(0);
  const edits = useRef(0);

  const fill = useCallback((r: AnswerRes) => {
    setRes(r); version.current = r.answer.version;
    setTitle(r.answer.title); setBody(r.answer.body); setBodies(r.answer.bodies ?? {}); setChans(r.answer.channels);
    setDirty(false);
  }, []);

  const load = useCallback(async () => {
    if (!answerId) return;
    try { fill(await crm.get<AnswerRes>(`/api/v1/brand/answers/${answerId}`)); setErr(null); } catch (e) { setErr(friendlyError(e)); }
  }, [answerId, fill]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const save = useCallback(async () => {
    if (!answerId || !res) return true;
    const mine = edits.current;
    setSaving(true);
    try {
      const r = await crm.put<{ version: number; status: Answer['status'] }>(`/api/v1/brand/answers/${answerId}`, { version: version.current, title, body, bodies, channels: chans });
      version.current = r.version;
      if (edits.current === mine) {
        setDirty(false);
        // The NMC check reads what was saved: refresh it, keeping what is being typed.
        const fresh = await crm.get<AnswerRes>(`/api/v1/brand/answers/${answerId}`).catch(() => null);
        if (fresh && edits.current === mine) { version.current = fresh.answer.version; setRes((p) => (p ? { ...p, flags: fresh.flags, answer: { ...p.answer, status: fresh.answer.status, note: fresh.answer.note, version: fresh.answer.version } } : p)); }
      } else if (r.status !== res.answer.status) setRes({ ...res, answer: { ...res.answer, status: r.status } });
      return true;
    } catch (e) { toast(friendlyError(e)); return false; } finally { setSaving(false); }
  }, [answerId, res, title, body, bodies, chans, toast]);

  // Saves a few seconds after the last change.
  useEffect(() => {
    if (!dirty) return;
    const t = setTimeout(() => void save(), 2500);
    return () => clearTimeout(t);
  }, [dirty, save]);

  const touch = () => { edits.current++; setDirty(true); };

  const act = async (key: string, path: string, payload?: unknown, done?: string) => {
    if (dirty && !(await save())) return;
    setBusy(key);
    try { fill(await crm.post<AnswerRes>(path, payload)); if (done) toast(done); } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const submit = async () => {
    if (dirty && !(await save())) return;
    setBusy('submit');
    try { await crm.post(`/api/v1/brand/answers/${answerId}/submit`); toast('Sent for approval.'); onSent(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  if (!answerId) return <Empty title="Pick a question to answer">Open a question from the Question Bank, and its answer opens here.</Empty>;
  if (err && !res) return <ErrorBox message={err} onRetry={load} />;
  if (!res) return <Skeleton h={640} />;

  const a = res.answer;
  const locked = a.status === 'approved' || !res.canEdit;
  const info = res.channels.find((c) => c.key === ch);
  const cur = chans.find((c) => c.platform === ch);
  const setChan = (patch: Partial<Channel>) => { setChans((l) => l.map((c) => (c.platform === ch ? { ...c, ...patch } : c))); touch(); };
  const text = lang === 'en' ? body : bodies[lang] ?? '';
  const setText = (v: string) => { if (lang === 'en') setBody(v); else setBodies((b) => ({ ...b, [lang]: v })); touch(); };
  const toApprove = a.claims.length + res.flags.length;

  return (
    <div className="bs-write">
      <div className="bs-write-top">
        <button type="button" className="crm-btn is-ghost is-sm" onClick={onBack}><ArrowLeft size={15} aria-hidden /> Questions</button>
        <span className="crm-sub">{a.topic}{a.times ? ` · asked ${a.times} ${a.times === 1 ? 'time' : 'times'}` : ''}</span>
        <span style={{ flex: 1 }} />
        <span className="crm-sub" aria-live="polite">{saving ? 'Saving…' : dirty ? 'Not saved yet' : 'Saved'}</span>
        <Pill tone={a.status === 'approved' ? 'ok' : a.status === 'waiting' ? 'warn' : a.status === 'sent_back' ? 'bad' : 'info'}>
          {a.status === 'approved' ? `Approved by ${a.approvedByName}` : a.status === 'waiting' ? 'Waiting for approval' : a.status === 'sent_back' ? 'Sent back' : 'Writing'}
        </Pill>
        {!locked && a.status !== 'waiting' && (
          <button type="button" className="crm-btn is-sm" disabled={busy === 'submit'} onClick={() => void submit()}>Send for approval</button>
        )}
      </div>

      <div>
        <h2 className="bs-question" lang={a.questionLanguage === 'hinglish' ? 'en' : a.questionLanguage ?? 'en'}>{a.question}</h2>
        {a.others.length > 0 && <p className="crm-sub" style={{ margin: '4px 0 0' }}>Also asked as: {a.others.map((o) => `“${o}”`).join(' · ')}</p>}
      </div>

      {a.note && <div className="bs-banner" role="status"><AlertTriangle size={16} aria-hidden /> <span>{a.note}</span></div>}
      {a.status === 'approved' && (
        <div className="bs-banner is-ok" role="status">
          <CheckCircle2 size={16} aria-hidden />
          <span>
            Approved. The article is in <Link href={a.articleId ? `/admin/website?id=${a.articleId}` : '/admin/website'}>Manage website</Link> ready to publish,
            and the posts are in <Link href="/admin/social?tab=publish">Social → Publish</Link> as a draft to schedule.
          </span>
        </div>
      )}

      <div className="bs-split">
        <section className="crm-card bs-main">
          <div className="crm-card-head">
            <h3 className="crm-h" style={{ margin: 0 }}>Full answer</h3>
            {a.aiDrafted && <Pill tone="neutral">Drafted with Vita · check every sentence</Pill>}
            <span style={{ flex: 1 }} />
            <div className="crm-chips" role="group" aria-label="Language">
              {LANGS.map((l) => <button key={l.key} type="button" className="crm-chip is-soft" aria-pressed={lang === l.key} onClick={() => setLang(l.key)}>{l.label}</button>)}
            </div>
          </div>

          <label className="crm-field">Title on his website
            <input className="crm-input" value={title} disabled={locked} maxLength={200} onChange={(e) => { setTitle(e.target.value); touch(); }} />
          </label>
          <label className="crm-field" style={{ marginTop: 12 }}>
            {lang === 'en' ? 'The answer (paragraphs separated by a blank line)' : `The answer in ${LANGS.find((l) => l.key === lang)?.label}`}
            <textarea className="crm-textarea bs-body" rows={12} value={text} disabled={locked} dir={lang === 'ur' ? 'rtl' : undefined} lang={lang}
              onChange={(e) => setText(e.target.value)} placeholder={lang === 'en' ? 'Write the answer, or let Vita write a first draft.' : 'Press Translate to start from the English answer.'} />
          </label>

          {!locked && (
            <div className="bs-tools">
              {lang === 'en' ? (
                <>
                  <input className="crm-input bs-notes" value={notes} onChange={(e) => setNotes(e.target.value)} placeholder="Points he wants made (optional)" aria-label="Points he wants made" />
                  <button type="button" className="crm-btn is-secondary is-sm" disabled={!!busy} onClick={() => void act('draft', `/api/v1/brand/answers/${answerId}/ai/draft`, { notes }, 'Vita filled in the empty parts.')}>
                    <Sparkles size={15} aria-hidden /> {busy === 'draft' ? 'Writing…' : body.trim() ? 'Fill empty channels' : 'Write a first draft'}
                  </button>
                  {body.trim().length > 0 && (
                    <button type="button" className="crm-btn is-ghost is-sm" disabled={!!busy} onClick={() => { if (confirm('Rewrite the answer and every channel? Your changes will be replaced.')) void act('draft', `/api/v1/brand/answers/${answerId}/ai/draft?all=true`, { notes }, 'Rewritten.'); }}>Rewrite all</button>
                  )}
                </>
              ) : (
                <button type="button" className="crm-btn is-secondary is-sm" disabled={!!busy || body.trim().length < 40} onClick={() => void act('tr', `/api/v1/brand/answers/${answerId}/ai/translate`, { language: lang }, 'Translated. Read it through before sending.')}>
                  <Languages size={15} aria-hidden /> {busy === 'tr' ? 'Translating…' : bodies[lang] ? 'Translate again' : 'Translate from English'}
                </button>
              )}
            </div>
          )}

          <div className="bs-channels">
            <div className="crm-card-head" style={{ marginBottom: 8 }}>
              <h3 className="crm-h" style={{ margin: 0 }}>Version for each channel</h3>
              <span className="crm-sub">Each one gets a tracked link, so leads show where they came from</span>
            </div>
            {[true, false].map((ads) => (
              <div key={String(ads)} className="bs-chan-group">
                <span className="bs-chan-group-label">{ads ? 'With ads' : 'Without ads'}</span>
                <div className="crm-chips" role="tablist" aria-label={ads ? 'Channels with ads' : 'Channels without ads'}>
                  {chans.filter((c) => (res.channels.find((x) => x.key === c.platform)?.ads ?? false) === ads).map((c) => {
                    const i = res.channels.find((x) => x.key === c.platform);
                    return (
                      <button key={c.platform} type="button" role="tab" className="crm-chip is-soft" aria-selected={ch === c.platform} onClick={() => setCh(c.platform)}>
                        <span className={`bs-dot${i?.how === 'direct' ? ' is-auto' : i?.how === 'here' ? ' is-here' : ''}${c.on ? '' : ' is-off'}`} aria-hidden /> {i?.label ?? c.platform}
                      </button>
                    );
                  })}
                </div>
              </div>
            ))}
            {cur && info && (
              <div className="bs-chan">
                <div className="bs-chan-head">
                  <span className="crm-sub">{info.note}</span>
                  <span className={`crm-sub${cur.text.length > info.max ? ' bs-over' : ''}`}>{cur.text.length.toLocaleString('en-IN')} of {info.max.toLocaleString('en-IN')}</span>
                </div>
                <textarea className="crm-textarea" rows={8} value={cur.text} disabled={locked || !cur.on} onChange={(e) => setChan({ text: e.target.value })} aria-label={`${info.label} version`} />
                <label className="bs-check"><input type="checkbox" checked={cur.on} disabled={locked} onChange={(e) => setChan({ on: e.target.checked })} /> Include {info.label}</label>
              </div>
            )}
          </div>
        </section>

        <aside className="bs-side">
          <section className="crm-card">
            <div className="crm-card-head" style={{ marginBottom: 10 }}>
              <h3 className="crm-h" style={{ margin: 0 }}>NMC check</h3>
              <span style={{ flex: 1 }} />
              {!locked && <button type="button" className="crm-btn is-ghost is-sm" disabled={!!busy || body.trim().length < 40} onClick={() => void act('check', `/api/v1/brand/answers/${answerId}/check`, undefined, 'Checked.')}><ShieldCheck size={15} aria-hidden /> {busy === 'check' ? 'Checking…' : 'Check claims'}</button>}
            </div>
            {toApprove === 0 ? (
              <p className="bs-ok"><CheckCircle2 size={16} aria-hidden /> Nothing found: no “best”, no promised results, no patient stories{a.claims.length === 0 ? '. Press Check claims to list medical claims for him to confirm.' : '.'}</p>
            ) : (
              <ul className="bs-flags">
                {res.flags.map((f, i) => <li key={`f${i}`}><strong>Change:</strong> “{f.text}” <span className="crm-sub">{f.why}</span></li>)}
                {a.claims.map((c, i) => <li key={`c${i}`} className="is-claim"><strong>Confirm:</strong> “{c.text}” <span className="crm-sub">{c.why}</span></li>)}
              </ul>
            )}
            <p className="crm-sub" style={{ marginBottom: 0 }}>The check explains; it never changes his words. It runs again when the answer is saved.</p>
          </section>
          {res.footer && (
            <section className="crm-card">
              <h3 className="crm-h" style={{ marginTop: 0 }}>Shown with every post</h3>
              <p style={{ margin: 0, fontSize: 14 }}>{res.footer}</p>
              {a.aiDrafted && <p className="crm-sub" style={{ marginBottom: 0 }}>The website article is marked as written with AI help and reviewed by him.</p>}
            </section>
          )}
        </aside>
      </div>
    </div>
  );
}
