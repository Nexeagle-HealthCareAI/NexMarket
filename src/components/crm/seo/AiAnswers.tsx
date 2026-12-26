'use client';

import { useMemo, useState } from 'react';
import { Pencil, Plus } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Modal, Pill, friendlyError } from '@/components/crm/ui';
import { doc } from '@/lib/crm/access';

export interface AiQuestion { id: string; text: string; lang: string; where?: 'search' | 'maps' }
export interface AiAnswer {
  id: string; questionId: string; month: string; engine: string; namesDoctor: boolean; namesHospital: boolean; firstNamed?: string | null;
  summary: string; sources: string[]; wrong?: string | null; checkedAt: string; checkedBy?: string | null;
}
export interface GoogleAi {
  from: string; to: string; clicks: number; impressions: number; prevClicks: number; prevImpressions: number; share: number | null;
  months: { month: string; clicks: number; impressions: number }[];
  pages: { page: string; clicks: number; impressions: number }[];
}
export interface BingAiMonth { month: string; citations: number; citedPages: number; queries: string[]; pages: string[]; note?: string | null; savedAt: string; savedBy?: string | null }
export interface AiData {
  questions: AiQuestion[]; months: string[]; answers: AiAnswer[]; thisMonth: string;
  engines?: string[]; google?: GoogleAi | null; bing?: BingAiMonth[];
}

const LANG: Record<string, string> = { en: 'English', hi: 'Hindi', hinglish: 'Hinglish', bn: 'Bengali', ur: 'Urdu' };
const monthText = (m: string) => new Date(`${m}-01T00:00:00`).toLocaleDateString('en-IN', { month: 'long', year: 'numeric' });
const shortMonth = (m: string) => new Date(`${m}-01T00:00:00`).toLocaleDateString('en-IN', { month: 'short' });
const dayText = (d: string) => new Date(`${d}T00:00:00`).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' });
const host = (u: string) => { try { return new URL(u).hostname.replace(/^www\./, ''); } catch { return u; } };
const num = (n: number) => Math.round(n).toLocaleString('en-IN');
const lines = (s: string) => s.split('\n').map((x) => x.trim()).filter(Boolean);

function Change({ now, before }: { now: number; before: number }) {
  if (before <= 0) return null;
  const pct = Math.round((100 * (now - before)) / before);
  return <em className={pct >= 0 ? 'seo-up' : 'seo-down'}>{pct >= 0 ? '+' : ''}{pct}% on the 28 days before</em>;
}

/** Google's own AI figures from Search Console: AI Overviews and AI Mode together. */
function GoogleAiCard({ g }: { g: GoogleAi | null | undefined }) {
  const max = Math.max(1, ...(g?.months ?? []).map((m) => m.impressions));
  return (
    <section className="crm-card ws-card">
      <div className="ws-card-head"><h2 className="ws-h2">Google&apos;s AI Overviews and AI Mode</h2></div>
      {!g ? (
        <p className="crm-sub" style={{ margin: 0 }}>Nothing yet. The next Google sync reads these figures from Search Console, back to 18 May 2026 the first time.</p>
      ) : (
        <>
          <div className="seo-figs">
            <div><strong>{num(g.impressions)}</strong><span>times a page was shown in an AI answer, {dayText(g.from)} to {dayText(g.to)}</span><Change now={g.impressions} before={g.prevImpressions} /></div>
            <div><strong>{num(g.clicks)}</strong><span>clicks from AI answers</span><Change now={g.clicks} before={g.prevClicks} /></div>
            <div><strong>{g.share == null ? '–' : `${g.share}%`}</strong><span>of all Google impressions were in AI answers</span></div>
          </div>
          {g.months.length > 1 && (
            <div className="seo-ai-bars" aria-label="Impressions in AI answers by month">
              {g.months.map((m) => (
                <div key={m.month} title={`${monthText(m.month)}: ${num(m.impressions)} impressions, ${num(m.clicks)} clicks`}>
                  <span style={{ height: `${Math.max(3, (100 * m.impressions) / max)}%` }} />
                  <small>{shortMonth(m.month)}</small>
                </div>
              ))}
            </div>
          )}
          {g.pages.length > 0 && (
            <table className="crm-table seo-ai-pages">
              <thead><tr><th>Page shown in AI answers (28 days)</th><th>Impressions</th><th>Clicks</th></tr></thead>
              <tbody>{g.pages.map((p) => <tr key={p.page}><td>{p.page}</td><td>{num(p.impressions)}</td><td>{num(p.clicks)}</td></tr>)}</tbody>
            </table>
          )}
          <p className="crm-sub" style={{ margin: 0 }}>Google counts AI Overviews and AI Mode together and gives no search terms or position for them. These are real figures for the whole site, unlike the set questions below, which are a monthly sample.</p>
        </>
      )}
    </section>
  );
}

/** Bing's AI Performance report: how often Copilot cites the website. Bing has no API for it, so a month is typed in. */
function BingCard({ list, editable, onChanged, toast }: { list: BingAiMonth[]; editable: boolean; onChanged: () => void; toast: (m: string) => void }) {
  const latest = list[0];
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [f, setF] = useState({ month: '', citations: '', citedPages: '', queries: '', pages: '', note: '' });
  const start = () => {
    const now = new Date(Date.now() + 5.5 * 3600 * 1000);
    const prev = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth() - 1, 1));
    setF({ month: `${prev.getUTCFullYear()}-${String(prev.getUTCMonth() + 1).padStart(2, '0')}`, citations: '', citedPages: '', queries: '', pages: '', note: '' });
    setOpen(true);
  };
  const save = async () => {
    setBusy(true);
    try {
      await crm.put('/api/v1/seo/ai/bing', { month: f.month, citations: Number(f.citations) || 0, citedPages: Number(f.citedPages) || 0, queries: lines(f.queries), pages: lines(f.pages), note: f.note || null });
      toast('Saved.'); setOpen(false); onChanged();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <section className="crm-card ws-card">
      <div className="ws-card-head">
        <h2 className="ws-h2">Bing Copilot citations</h2>
        {editable && <button type="button" className="crm-btn is-secondary is-sm" onClick={start}><Plus size={14} aria-hidden /> Add a month</button>}
      </div>
      {!latest ? (
        <p className="crm-sub" style={{ margin: 0 }}>Not added yet. In Bing Webmaster Tools open AI Performance, pick last month, and type the citations, cited pages and top grounding queries here (or ask Claude to save them from the download). Bing doesn&apos;t give these figures through its API.</p>
      ) : (
        <>
          <div className="seo-figs">
            <div><strong>{num(latest.citations)}</strong><span>citations in {monthText(latest.month)}</span>{list[1] && <em className={latest.citations >= list[1].citations ? 'seo-up' : 'seo-down'}>{list[1].citations} the month before</em>}</div>
            <div><strong>{num(latest.citedPages)}</strong><span>pages cited</span></div>
          </div>
          {latest.queries.length > 0 && <p className="crm-sub" style={{ margin: 0 }}>Searches Copilot answered with the website: {latest.queries.join(' · ')}</p>}
          {latest.pages.length > 0 && <p className="crm-sub" style={{ margin: 0 }}>Pages cited most: {latest.pages.join(' · ')}</p>}
          {latest.note && <p className="crm-sub" style={{ margin: 0 }}>{latest.note}</p>}
        </>
      )}
      {open && (
        <Modal title="Bing Copilot citations for a month" onClose={() => setOpen(false)}>
          <div className="seo-form">
            <label className="seo-field"><span>Month</span><input className="crm-input" type="month" value={f.month} onChange={(e) => setF({ ...f, month: e.target.value })} /></label>
            <label className="seo-field"><span>Total citations</span><input className="crm-input" inputMode="numeric" value={f.citations} onChange={(e) => setF({ ...f, citations: e.target.value })} /></label>
            <label className="seo-field"><span>Cited pages</span><input className="crm-input" inputMode="numeric" value={f.citedPages} onChange={(e) => setF({ ...f, citedPages: e.target.value })} /></label>
            <label className="seo-field"><span>Top grounding queries, one per line</span><textarea className="crm-textarea" rows={4} value={f.queries} onChange={(e) => setF({ ...f, queries: e.target.value })} /></label>
            <label className="seo-field"><span>Pages cited most, one per line</span><textarea className="crm-textarea" rows={3} value={f.pages} onChange={(e) => setF({ ...f, pages: e.target.value })} /></label>
            <label className="seo-field"><span>Note</span><input className="crm-input" value={f.note} onChange={(e) => setF({ ...f, note: e.target.value })} /></label>
          </div>
          <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 12 }}>
            <button type="button" className="crm-btn is-secondary" onClick={() => setOpen(false)}>Cancel</button>
            <button type="button" className="crm-btn" disabled={busy || !/^\d{4}-\d{2}$/.test(f.month)} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button>
          </div>
        </Modal>
      )}
    </section>
  );
}

const blankAnswer = { questionId: '', engine: '', namesDoctor: false, namesHospital: false, firstNamed: '', summary: '', wrong: '', sources: '' };

/** AI answers: Google's own AI figures, Bing Copilot citations, and the set questions asked each month of AI tools and on the Google listing. */
export function SeoAiTab({ data, editable, onChanged, toast }: { data: AiData; editable: boolean; onChanged: () => void; toast: (m: string) => void }) {
  const [month, setMonth] = useState(data.months[0] ?? data.thisMonth);
  const [editing, setEditing] = useState(false);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const [ans, setAns] = useState<typeof blankAnswer | null>(null);
  const engines = data.engines ?? ['Claude (web search)', 'Google AI Overview', 'Google AI Mode', 'Ask Maps (Google listing)', 'Bing Copilot', 'ChatGPT'];
  const answers = useMemo(() => data.answers.filter((a) => a.month === month), [data.answers, month]);
  const search = data.questions.filter((q) => (q.where ?? 'search') === 'search');
  const maps = data.questions.filter((q) => q.where === 'maps');
  const searchAnswers = answers.filter((a) => search.some((q) => q.id === a.questionId));
  const named = searchAnswers.filter((a) => a.namesDoctor).length;
  // The sources AI tools cite most this month: where to make sure the doctor's facts are right.
  const sources = useMemo(() => {
    const c = new Map<string, number>();
    answers.forEach((a) => a.sources.forEach((s) => c.set(host(s), (c.get(host(s)) ?? 0) + 1)));
    return [...c.entries()].sort((a, b) => b[1] - a[1]).slice(0, 8);
  }, [answers]);

  const save = async () => {
    const questions = text.split('\n').map((l) => l.split(';').map((x) => x.trim())).filter((x) => x[0])
      .map(([t, lang, id, where]) => ({ text: t, lang: lang || 'en', id: id || '', where: where === 'maps' ? 'maps' : 'search' }));
    setBusy(true);
    try { await crm.put('/api/v1/seo/ai/questions', { questions }); toast(`Saved ${questions.length} questions.`); setEditing(false); onChanged(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  const saveAnswer = async () => {
    if (!ans) return;
    setBusy(true);
    try {
      await crm.post('/api/v1/seo/ai/answer', {
        questionId: ans.questionId, engine: ans.engine, month: data.thisMonth, namesDoctor: ans.namesDoctor, namesHospital: ans.namesHospital,
        firstNamed: ans.firstNamed || null, summary: ans.summary, wrong: ans.wrong || null, sources: lines(ans.sources),
      });
      toast('Answer saved.'); setAns(null); setMonth(data.thisMonth); onChanged();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  const list = (qs: AiQuestion[]) => (
    <ul className="seo-checks">
      {qs.map((q) => {
        const as = answers.filter((a) => a.questionId === q.id);
        return (
          <li key={q.id}>
            <span />
            <div>
              <div className="seo-todo-head"><strong>{q.text}</strong><Pill tone="neutral">{LANG[q.lang] ?? q.lang}</Pill></div>
              {as.length === 0 ? <p className="crm-sub">Not asked this month.</p> : as.map((a) => (
                <div key={a.id} className="seo-answer">
                  <div className="seo-todo-tags">
                    <Pill tone="info">{a.engine}</Pill>
                    {a.namesDoctor ? <Pill tone="ok">Names {doc()}</Pill> : <Pill tone="warn">Doesn&apos;t name {doc()}</Pill>}
                    {a.namesHospital && <Pill tone="neutral">Names the hospital</Pill>}
                    {a.firstNamed && !a.namesDoctor && <span className="crm-sub">Named first: {a.firstNamed}</span>}
                  </div>
                  <p>{a.summary}</p>
                  {a.wrong && <p className="ws-warn">Wrong fact: {a.wrong}</p>}
                  {a.sources.length > 0 && <p className="crm-sub">Sources: {a.sources.map((s, i) => <span key={s}>{i > 0 ? ' · ' : ''}<a className="ws-link" href={s} target="_blank" rel="noreferrer">{host(s)}</a></span>)}</p>}
                </div>
              ))}
            </div>
          </li>
        );
      })}
    </ul>
  );

  return (
    <div className="seo-today">
      <GoogleAiCard g={data.google} />
      <BingCard list={data.bing ?? []} editable={editable} onChanged={onChanged} toast={toast} />

      <section className="crm-card ws-card">
        <div className="ws-card-head">
          <h2 className="ws-h2">Do AI tools name {doc()}?</h2>
          <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
            {data.months.length > 0 && <select className="crm-input" value={month} onChange={(e) => setMonth(e.target.value)} aria-label="Month">{data.months.map((m) => <option key={m} value={m}>{monthText(m)}</option>)}</select>}
            {editable && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setAns({ ...blankAnswer, questionId: data.questions[0]?.id ?? '', engine: engines[1] ?? '' })}><Plus size={14} aria-hidden /> Add an answer</button>}
            {editable && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => { setText(data.questions.map((q) => `${q.text} ; ${q.lang} ; ${q.id} ; ${q.where ?? 'search'}`).join('\n')); setEditing(true); }}><Pencil size={14} aria-hidden /> Edit questions</button>}
          </div>
        </div>
        <div className="seo-figs">
          <div><strong>{searchAnswers.length ? `${named} / ${searchAnswers.length}` : '–'}</strong><span>answers that name {doc()}</span></div>
          <div><strong>{searchAnswers.filter((a) => a.namesHospital).length}</strong><span>name the hospital</span></div>
          <div><strong>{answers.filter((a) => a.wrong).length}</strong><span>with a wrong fact</span></div>
          <div><strong>{data.questions.length}</strong><span>set questions</span></div>
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>
          Claude asks each question on the 1st of the month with its own web search and saves a short summary. The team can add what Google AI Mode, Copilot or ChatGPT answered; answers vary by person and day, so read them as a sign, not a rank.
        </p>
        {sources.length > 0 && <p className="crm-sub" style={{ margin: 0 }}>Most cited sources: {sources.map(([h, n]) => `${h} (${n})`).join(' · ')}. {doc()}&apos;s facts on these sites matter most.</p>}
      </section>

      <section className="crm-card ws-card" aria-label="Answers from AI search tools">
        <h2 className="ws-h2">Asked of AI search tools</h2>
        {data.months.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>No answers yet. The first check runs on the 1st of the month.</p> : list(search)}
      </section>

      {maps.length > 0 && (
        <section className="crm-card ws-card" aria-label="Answers on the Google listing">
          <h2 className="ws-h2">Asked on the Google listing (Ask Maps)</h2>
          <p className="crm-sub" style={{ margin: 0 }}>
            &quot;Ask about this place&quot; on Google Maps replaced the listing&apos;s questions and answers. Gemini answers from the listing, reviews and website, so a wrong answer here means a fact to correct in one of those. Open the listing on a phone, ask each question and add the answer with the tool &quot;Ask Maps (Google listing)&quot;. Google holds it back for some health categories; if the box doesn&apos;t appear, note that instead.
          </p>
          {list(maps)}
        </section>
      )}

      {ans && (
        <Modal title="Add an answer for this month" onClose={() => setAns(null)}>
          <div className="seo-form">
            <label className="seo-field"><span>Question</span><select className="crm-input" value={ans.questionId} onChange={(e) => setAns({ ...ans, questionId: e.target.value })}>{data.questions.map((q) => <option key={q.id} value={q.id}>{q.where === 'maps' ? 'Listing: ' : ''}{q.text}</option>)}</select></label>
            <label className="seo-field"><span>Which tool answered</span><select className="crm-input" value={ans.engine} onChange={(e) => setAns({ ...ans, engine: e.target.value })}>{engines.map((x) => <option key={x}>{x}</option>)}</select></label>
            <label className="seo-check"><input type="checkbox" checked={ans.namesDoctor} onChange={(e) => setAns({ ...ans, namesDoctor: e.target.checked })} /> Names {doc()}</label>
            <label className="seo-check"><input type="checkbox" checked={ans.namesHospital} onChange={(e) => setAns({ ...ans, namesHospital: e.target.checked })} /> Names the hospital</label>
            <label className="seo-field"><span>Who it named first, if not {doc()}</span><input className="crm-input" value={ans.firstNamed} onChange={(e) => setAns({ ...ans, firstNamed: e.target.value })} /></label>
            <label className="seo-field"><span>What it said, in two or three sentences</span><textarea className="crm-textarea" rows={3} value={ans.summary} onChange={(e) => setAns({ ...ans, summary: e.target.value })} /></label>
            <label className="seo-field"><span>A wrong fact, if any</span><input className="crm-input" value={ans.wrong} onChange={(e) => setAns({ ...ans, wrong: e.target.value })} /></label>
            <label className="seo-field"><span>Sources it showed, one address per line</span><textarea className="crm-textarea" rows={2} value={ans.sources} onChange={(e) => setAns({ ...ans, sources: e.target.value })} /></label>
          </div>
          <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 12 }}>
            <button type="button" className="crm-btn is-secondary" onClick={() => setAns(null)}>Cancel</button>
            <button type="button" className="crm-btn" disabled={busy || !ans.summary.trim()} onClick={() => void saveAnswer()}>{busy ? 'Saving…' : 'Save'}</button>
          </div>
        </Modal>
      )}

      {editing && (
        <Modal title="Set questions" onClose={() => setEditing(false)}>
          <p className="crm-sub">One per line: <code>question ; language ; id ; where</code>. Language is en, hi, hinglish, bn or ur. Where is search (AI search tools) or maps (the Google listing). Keep the id of a question to keep its history; leave it empty for a new one.</p>
          <textarea className="crm-textarea" rows={14} value={text} onChange={(e) => setText(e.target.value)} aria-label="Questions" />
          <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 10 }}>
            <button type="button" className="crm-btn is-secondary" onClick={() => setEditing(false)}>Cancel</button>
            <button type="button" className="crm-btn" disabled={busy} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button>
          </div>
        </Modal>
      )}
    </div>
  );
}
