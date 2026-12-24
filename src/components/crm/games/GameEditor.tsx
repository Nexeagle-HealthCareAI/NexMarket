'use client';

import { useMemo, useState } from 'react';
import QRCode from 'qrcode';
import { AlertTriangle, ArrowDown, ArrowLeft, ArrowUp, BarChart3, Check, Copy, Download, ExternalLink, MapPin, Pause, Play, Plus, Save, Send, Trash2, Undo2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, Modal, Pill, Skeleton, copyText, useLoader, useToast } from '@/components/crm/ui';
import { QrCode } from '@/components/crm/QrPoster';
import { SCENES, STATUS, TEMPLATES, blankQuestion, gameLink, type GameDetail, type Question } from './shared';

type Draft = Pick<GameDetail, 'title' | 'slug' | 'template' | 'specialty' | 'language' | 'doctorName' | 'doctorLines' | 'whatsApp' | 'whatsAppText' | 'askVillage' | 'questions'>;
const toDraft = (g: GameDetail): Draft => ({
  title: g.title, slug: g.slug, template: g.template, specialty: g.specialty, language: g.language,
  doctorName: g.doctorName, doctorLines: g.doctorLines, whatsApp: g.whatsApp, whatsAppText: g.whatsAppText,
  askVillage: g.askVillage, questions: g.questions.map((q) => ({ ...q, options: [...q.options] })),
});

export function GameEditor({ id, editable, onBack, onResults }: { id: string; editable: boolean; onBack: () => void; onResults: () => void }) {
  const { data: g, error, loading, reload } = useLoader(() => crm.get<GameDetail>(`/api/v1/games/${id}`), [id]);
  const [d, setD] = useState<Draft | null>(null);
  const [toast, showToast] = useToast();
  const [busy, setBusy] = useState(false);
  const [sendBack, setSendBack] = useState(false);
  // A fresh load (after saving, sending or approving) resets the form to what was saved.
  const [seen, setSeen] = useState<GameDetail | null>(null);
  if (g && g !== seen) { setSeen(g); setD(toDraft(g)); }
  const dirty = useMemo(() => !!g && !!d && JSON.stringify(toDraft(g)) !== JSON.stringify(d), [g, d]);

  if (loading && !g) return <Skeleton h={480} />;
  if (error || !g || !d) return <ErrorBox message={error ?? 'Could not open this game.'} onRetry={reload} />;

  const set = <K extends keyof Draft>(k: K, v: Draft[K]) => setD({ ...d, [k]: v });
  const setQ = (i: number, q: Partial<Question>) => set('questions', d.questions.map((x, k) => (k === i ? { ...x, ...q } : x)));
  const moveQ = (i: number, by: number) => {
    const qs = [...d.questions]; const j = i + by;
    if (j < 0 || j >= qs.length) return;
    [qs[i], qs[j]] = [qs[j], qs[i]]; set('questions', qs);
  };

  const act = async (fn: () => Promise<unknown>, done: string) => {
    setBusy(true);
    try { await fn(); showToast(done); await reload(); }
    catch (e) { showToast(friendlyError(e)); }
    finally { setBusy(false); }
  };
  const save = () => crm.put(`/api/v1/games/${id}`, d);
  const ro = !editable;

  return (
    <>
      {toast}
      <div className="gm-head">
        <button type="button" className="crm-btn is-ghost is-sm" onClick={onBack}><ArrowLeft size={15} aria-hidden /> All games</button>
        <h1 className="crm-h1 gm-h1">{d.title || 'Untitled game'}</h1>
        <Pill tone={STATUS[g.status].tone} dot>{STATUS[g.status].label}</Pill>
        <span style={{ flex: 1 }} />
        <button type="button" className="crm-btn is-secondary is-sm" onClick={onResults}><BarChart3 size={14} aria-hidden /> Results</button>
        {g.hasLiveCopy && <a className="crm-btn is-secondary is-sm" href={gameLink(g.slug)} target="_blank" rel="noreferrer"><ExternalLink size={14} aria-hidden /> Open the game</a>}
      </div>

      <StatusNote g={g} dirty={dirty} />

      <div className="gm-edit">
        <div className="gm-col">
          <section className="crm-card">
            <h2 className="gm-h2">Details</h2>
            <div className="gm-form two">
              <label className="crm-field">Name people see<input className="crm-input" disabled={ro} value={d.title} onChange={(e) => set('title', e.target.value)} /></label>
              <label className="crm-field">Link<input className="crm-input" disabled={ro || g.hasLiveCopy} value={d.slug} onChange={(e) => set('slug', e.target.value.toLowerCase().replace(/[^a-z0-9-]/g, '-'))} />
                <span className="crm-sub">{g.hasLiveCopy ? 'Fixed: printed QR codes use it.' : gameLink(d.slug || '…')}</span></label>
              <label className="crm-field">Style
                <select className="crm-select" disabled={ro} value={d.template} onChange={(e) => set('template', e.target.value)}>
                  {Object.entries(TEMPLATES).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
                </select>
              </label>
              <label className="crm-field">Specialty<input className="crm-input" disabled={ro} value={d.specialty} onChange={(e) => set('specialty', e.target.value)} /></label>
              <label className="crm-field">Doctor shown at the end<input className="crm-input" disabled={ro} value={d.doctorName} onChange={(e) => set('doctorName', e.target.value)} /></label>
              <label className="crm-field wide">Doctor&apos;s lines (degree, hospital, OPD days; one per line)<textarea className="crm-textarea" disabled={ro} rows={3} value={d.doctorLines} onChange={(e) => set('doctorLines', e.target.value)} /></label>
              <label className="crm-field">WhatsApp for appointments<input className="crm-input" disabled={ro} inputMode="tel" value={d.whatsApp} onChange={(e) => set('whatsApp', e.target.value)} placeholder="92346 06330" /></label>
              <label className="crm-field">First message in WhatsApp<input className="crm-input" disabled={ro} value={d.whatsAppText} onChange={(e) => set('whatsAppText', e.target.value)} />
                <span className="crm-sub">&quot;(Game: {d.slug || '…'})&quot; is added, so the chat is counted as this game&apos;s lead.</span></label>
              <label className="gm-check wide"><input type="checkbox" disabled={ro} checked={d.askVillage} onChange={(e) => set('askVillage', e.target.checked)} /> At the end, ask which village the player is from (they can skip it)</label>
            </div>
          </section>

          <section className="crm-card">
            <h2 className="gm-h2">Questions <span className="crm-sub">({d.questions.length}; 5 to 8 works best)</span></h2>
            <div className="gm-qs">
              {d.questions.map((q, i) => (
                <div key={i} className="gm-q">
                  <div className="gm-q-head">
                    <strong>Penalty {i + 1}</strong>
                    <span style={{ flex: 1 }} />
                    {!ro && <>
                      <button type="button" className="crm-btn is-ghost is-sm" aria-label="Move up" disabled={i === 0} onClick={() => moveQ(i, -1)}><ArrowUp size={14} /></button>
                      <button type="button" className="crm-btn is-ghost is-sm" aria-label="Move down" disabled={i === d.questions.length - 1} onClick={() => moveQ(i, 1)}><ArrowDown size={14} /></button>
                      <button type="button" className="crm-btn is-ghost is-sm" aria-label="Remove question" onClick={() => set('questions', d.questions.filter((_, k) => k !== i))}><Trash2 size={14} /></button>
                    </>}
                  </div>
                  <label className="crm-field">Question, in simple words<input className="crm-input" disabled={ro} value={q.q} onChange={(e) => setQ(i, { q: e.target.value })} /></label>
                  <fieldset className="gm-opts" disabled={ro}>
                    <legend>Answers (tick the right one)</legend>
                    {q.options.map((o, k) => (
                      <div key={k} className="gm-opt">
                        <input type="radio" name={`ans-${i}`} aria-label={`Answer ${k + 1} is right`} checked={q.answer === k} onChange={() => setQ(i, { answer: k })} />
                        <input className="crm-input" value={o} placeholder={`Answer ${k + 1}`} onChange={(e) => setQ(i, { options: q.options.map((x, j) => (j === k ? e.target.value : x)) })} />
                        {q.options.length > 2 && <button type="button" className="crm-btn is-ghost is-sm" aria-label="Remove answer" onClick={() => setQ(i, { options: q.options.filter((_, j) => j !== k), answer: q.answer === k ? 0 : q.answer > k ? q.answer - 1 : q.answer })}><Trash2 size={13} /></button>}
                      </div>
                    ))}
                    {q.options.length < 4 && <button type="button" className="crm-btn is-ghost is-sm" onClick={() => setQ(i, { options: [...q.options, ''] })}><Plus size={13} aria-hidden /> Add an answer</button>}
                  </fieldset>
                  <label className="crm-field">Explanation shown after the answer<textarea className="crm-textarea" disabled={ro} rows={2} value={q.explain} onChange={(e) => setQ(i, { explain: e.target.value })} /></label>
                  {d.template === 'newyear' && (
                    <label className="crm-field">Resolution line for the end card (optional)<input className="crm-input" disabled={ro} value={q.tip ?? ''} placeholder="पेशाब देर तक नहीं रोकेंगे" onChange={(e) => setQ(i, { tip: e.target.value })} /></label>
                  )}
                  <label className="crm-field">Drawing
                    <select className="crm-select" disabled={ro} value={q.scene} onChange={(e) => setQ(i, { scene: e.target.value })}>
                      {g.scenes.map((s) => <option key={s} value={s}>{SCENES[s] ?? s}</option>)}
                    </select>
                  </label>
                </div>
              ))}
              {!ro && d.questions.length < 15 && <button type="button" className="crm-btn is-secondary" onClick={() => set('questions', [...d.questions, blankQuestion()])}><Plus size={15} aria-hidden /> Add a question</button>}
            </div>
          </section>
        </div>

        <aside className="gm-col side">
          <section className="crm-card">
            <h2 className="gm-h2">Check and go live</h2>
            {g.words.length > 0 && (
              <div className="gm-warn"><AlertTriangle size={15} aria-hidden /> <span>Look again at these words; the medical council doesn&apos;t allow claims or prices in health promotion: <strong>{g.words.join(', ')}</strong></span></div>
            )}
            {g.problems.length > 0 && <ul className="gm-problems">{g.problems.map((p) => <li key={p}>{p}</li>)}</ul>}
            {dirty && <p className="crm-sub">Save first; the checks above are for the saved version.</p>}
            <div className="gm-stack">
              {editable && <button type="button" className="crm-btn" disabled={busy || !dirty} onClick={() => act(save, 'Saved')}><Save size={15} aria-hidden /> Save</button>}
              {editable && g.status !== 'review' && <button type="button" className="crm-btn is-secondary" disabled={busy || dirty || g.problems.length > 0} onClick={() => act(() => crm.post(`/api/v1/games/${id}/submit`), 'Sent to the doctor to check')}><Send size={15} aria-hidden /> Send for the doctor&apos;s check</button>}
              {g.canReview && g.status === 'review' && <>
                <button type="button" className="crm-btn is-ok" disabled={busy || dirty} onClick={() => act(() => crm.post(`/api/v1/games/${id}/approve`), 'Approved: players see this version now')}><Check size={15} aria-hidden /> Approve and go live</button>
                <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => setSendBack(true)}><Undo2 size={15} aria-hidden /> Send back with a note</button>
              </>}
              {editable && g.status === 'live' && <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => act(() => crm.post(`/api/v1/games/${id}/pause`), 'Paused')}><Pause size={15} aria-hidden /> Pause</button>}
              {editable && g.status === 'paused' && <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => act(() => crm.post(`/api/v1/games/${id}/resume`), 'Live again')}><Play size={15} aria-hidden /> Go live again</button>}
            </div>
          </section>

          <Places g={g} editable={editable} reload={reload} toast={showToast} />
          <Preview d={d} />
        </aside>
      </div>
      {sendBack && <SendBack id={id} onClose={() => setSendBack(false)} onDone={() => { setSendBack(false); showToast('Sent back'); reload(); }} />}
    </>
  );
}

function StatusNote({ g, dirty }: { g: GameDetail; dirty: boolean }) {
  const when = g.reviewedAt ? new Date(g.reviewedAt).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' }) : '';
  let text = '';
  if (g.status === 'draft') text = 'Not live yet. Fill in the questions, save, and send it for the doctor\'s check.';
  if (g.status === 'review') text = g.hasLiveCopy ? 'Changes are with the doctor. Players still see the version approved earlier.' : 'With the doctor. It goes live when they approve it.';
  if (g.status === 'live') text = `Live. Last checked: ${g.reviewedByName ?? 'the doctor'}${when ? `, ${when}` : ''}. Changes you save go live only after the doctor checks them again.`;
  if (g.status === 'paused') text = 'Paused. People who scan see "paused for now".';
  return (
    <div className="gm-note">
      <span>{text}{dirty ? ' You have unsaved changes.' : ''}</span>
      {g.reviewNote && <span className="gm-review-note">Doctor&apos;s note: {g.reviewNote}</span>}
    </div>
  );
}

function Places({ g, editable, reload, toast }: { g: GameDetail; editable: boolean; reload: () => Promise<void>; toast: (m: string) => void }) {
  const [name, setName] = useState('');
  const [busy, setBusy] = useState(false);
  const [show, setShow] = useState<{ name: string; code: string | null } | null>(null);
  const add = async () => {
    setBusy(true);
    try { await crm.post(`/api/v1/games/${g.id}/places`, { name }); setName(''); toast('Place added'); await reload(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const rows = [{ id: 'link', name: 'Shared link (no place)', code: null as string | null }, ...g.places];
  return (
    <section className="crm-card">
      <h2 className="gm-h2"><MapPin size={16} aria-hidden /> QR codes by place</h2>
      <p className="crm-sub" style={{ marginTop: 0 }}>Make one QR code for each poster or banner, so Results shows where people scanned.</p>
      <ul className="gm-places">
        {rows.map((p) => (
          <li key={p.id}>
            <span style={{ flex: 1, minWidth: 0 }}>{p.name}{p.code && <small className="crm-sub"> ?p={p.code}</small>}</span>
            <button type="button" className="crm-btn is-ghost is-sm" onClick={() => setShow({ name: p.name, code: p.code })}>QR code</button>
            <button type="button" className="crm-btn is-ghost is-sm" aria-label="Copy link" onClick={() => { copyText(gameLink(g.slug, p.code)); toast('Link copied'); }}><Copy size={13} /></button>
          </li>
        ))}
      </ul>
      {editable && (
        <div className="gm-opt">
          <input className="crm-input" value={name} placeholder="e.g. Kadwa East match gate" onChange={(e) => setName(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter' && name.trim()) add(); }} />
          <button type="button" className="crm-btn is-secondary is-sm" disabled={busy || !name.trim()} onClick={add}><Plus size={13} aria-hidden /> Add</button>
        </div>
      )}
      {show && <QrModal slug={g.slug} title={g.title} place={show} live={g.hasLiveCopy} onClose={() => setShow(null)} />}
    </section>
  );
}

function QrModal({ slug, title, place, live, onClose }: { slug: string; title: string; place: { name: string; code: string | null }; live: boolean; onClose: () => void }) {
  const link = gameLink(slug, place.code);
  const download = async (kind: 'png' | 'svg') => {
    const a = document.createElement('a');
    if (kind === 'png') a.href = await QRCode.toDataURL(link, { margin: 2, width: 1024, errorCorrectionLevel: 'M' });
    else a.href = URL.createObjectURL(new Blob([await QRCode.toString(link, { type: 'svg', margin: 1, errorCorrectionLevel: 'M' })], { type: 'image/svg+xml' }));
    a.download = `${slug}${place.code ? `-${place.code}` : ''}-qr.${kind}`;
    document.body.appendChild(a); a.click(); a.remove();
  };
  return (
    <Modal title={`QR code · ${place.name}`} onClose={onClose} actions={<>
      <button type="button" className="crm-btn is-secondary" onClick={() => download('svg')}><Download size={15} aria-hidden /> SVG for print</button>
      <button type="button" className="crm-btn" onClick={() => download('png')}><Download size={15} aria-hidden /> PNG</button>
    </>}>
      <div className="gm-qr">
        <QrCode text={link} size={240} label={`QR code that opens ${title}`} />
        <code>{link}</code>
        {!live && <p className="gm-warn"><AlertTriangle size={15} aria-hidden /> The game isn&apos;t live yet: scanning it shows &quot;not available&quot; until the doctor approves it.</p>}
      </div>
    </Modal>
  );
}

function SendBack({ id, onClose, onDone }: { id: string; onClose: () => void; onDone: () => void }) {
  const [note, setNote] = useState('');
  const [err, setErr] = useState<string | null>(null);
  const go = async () => {
    try { await crm.post(`/api/v1/games/${id}/send-back`, { note }); onDone(); } catch (e) { setErr(friendlyError(e)); }
  };
  return (
    <Modal title="Send the game back" onClose={onClose} actions={<>
      <button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button>
      <button type="button" className="crm-btn" onClick={go}>Send back</button>
    </>}>
      <label className="crm-field">What should change?<textarea className="crm-textarea" rows={4} value={note} onChange={(e) => setNote(e.target.value)} /></label>
      {err && <ErrorBox message={err} />}
    </Modal>
  );
}

/** A rough phone view of the first question, so the team sees the length of the words on a small screen. */
function Preview({ d }: { d: Draft }) {
  const [i, setI] = useState(0);
  const q = d.questions[Math.min(i, d.questions.length - 1)];
  return (
    <section className="crm-card">
      <h2 className="gm-h2">Phone preview</h2>
      <div className="gm-phone" aria-label="Phone preview">
        <div className="gm-phone-top"><strong>{d.title || 'सेहत का खेल'}</strong><span>{d.questions.length} आसान सवाल</span></div>
        {q ? (
          <div className="gm-phone-card">
            <small>पेनल्टी {Math.min(i, d.questions.length - 1) + 1} / {d.questions.length}</small>
            <p className="gm-phone-q">{q.q || '…'}</p>
            {q.options.map((o, k) => <span key={k} className={`gm-phone-opt${k === q.answer ? ' ok' : ''}`}>{o || '…'}</span>)}
            <p className="gm-phone-e">{q.explain}</p>
          </div>
        ) : <div className="gm-phone-card"><p>Add a question to see it here.</p></div>}
      </div>
      {d.questions.length > 1 && (
        <div className="gm-opt" style={{ justifyContent: 'center' }}>
          <button type="button" className="crm-btn is-ghost is-sm" disabled={i === 0} onClick={() => setI(i - 1)}>Previous</button>
          <button type="button" className="crm-btn is-ghost is-sm" disabled={i >= d.questions.length - 1} onClick={() => setI(i + 1)}>Next</button>
        </div>
      )}
    </section>
  );
}
