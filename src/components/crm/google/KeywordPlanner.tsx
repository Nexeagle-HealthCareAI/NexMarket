'use client';

import { useCallback, useEffect, useMemo, useState } from 'react';
import { ArrowLeft, RefreshCw, Search } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, Modal, Skeleton, useCopy, useLoader } from '@/components/crm/ui';
import { money, n0 } from './shared';

// ─── Shapes ─────────────────────────────────────────────────────────────────────────────────────────────

type Mode = 'words' | 'page' | 'department';
type Lang = 'both' | 'hi' | 'en';
interface Topic { id: string; name: string; department?: string | null }
interface Query { mode: Mode; seeds: string[]; url?: string | null; dept?: string | null; places: string[]; lang: Lang }
interface Options {
  ready: boolean; why?: string | null; currency: string; siteUrl?: string | null;
  districts: string[]; departments: string[]; topics: Topic[]; recent: { query: Query; count: number; at: string }[];
}
export interface Idea {
  text: string; searches: number; competition: '' | 'low' | 'medium' | 'high'; bidLow: number | null; bidHigh: number | null;
  months: number[]; peaks: number[]; lang: string; keywordId?: string | null; position: number | null; impressions: number; clicks: number;
  adClicks: number; adCost: number; gbpViews: number; topic: { id: string; name: string } | null;
}
interface IdeasRes { at: string; cached: boolean; keepDays: number; query: Query; places: string[]; lang: Lang; currency: string; months: string[]; total: number; ideas: Idea[] }

const MONTH = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
const LANGS: { key: Lang; label: string }[] = [{ key: 'both', label: 'Hindi and English' }, { key: 'hi', label: 'Hindi' }, { key: 'en', label: 'English' }];
const COMP: Record<string, string> = { low: 'Low', medium: 'Medium', high: 'High', '': '—' };
const dateLabel = (iso: string) => new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short' }).format(new Date(iso));

/** "Apr – Jun", "Nov – Jan", "Steady" from calendar months (1–12). */
export function peakText(peaks: number[]) {
  if (peaks.length === 0) return 'Steady';
  const runs: [number, number][] = [];
  for (const m of [...new Set(peaks)].sort((x, y) => x - y)) {
    const last = runs[runs.length - 1];
    if (last && last[1] + 1 === m) last[1] = m; else runs.push([m, m]);
  }
  // A run ending in December joins one starting in January.
  if (runs.length > 1 && runs[0][0] === 1 && runs[runs.length - 1][1] === 12) { runs[0][0] = runs[runs.length - 1][0]; runs.pop(); }
  return runs.map(([x, y]) => (x === y ? MONTH[x - 1] : `${MONTH[x - 1]} – ${MONTH[y - 1]}`)).join(', ');
}

/** What the hospital already has for a search term, as small labels. */
export function flagsOf(i: Pick<Idea, 'position' | 'adClicks' | 'gbpViews'>) {
  const f: { text: string; tone: 'rank' | 'paid' | 'list' | 'gap' }[] = [];
  if (i.position != null) f.push({ text: `Google #${Math.round(i.position)}`, tone: 'rank' });
  if (i.adClicks > 0) f.push({ text: 'In our ads', tone: 'paid' });
  if (i.gbpViews > 0) f.push({ text: 'Shows our listing', tone: 'list' });
  if (f.length === 0) f.push({ text: 'Not ranking', tone: 'gap' });
  return f;
}

export function Spark({ values, label, w = 96, h = 28 }: { values: number[]; label: string; w?: number; h?: number }) {
  if (values.length < 2) return <span className="crm-sub">—</span>;
  const max = Math.max(1, ...values);
  const pts = values.map((v, i) => `${((i * (w - 2)) / (values.length - 1) + 1).toFixed(1)},${(h - 2 - (v / max) * (h - 6)).toFixed(1)}`).join(' ');
  return (
    <svg width={w} height={h} viewBox={`0 0 ${w} ${h}`} role="img" aria-label={label} className="kp-spark">
      <polyline points={pts} fill="none" stroke="currentColor" strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
    </svg>
  );
}

// ─── The tab ────────────────────────────────────────────────────────────────────────────────────────────

/**
 * Google → Keyword Planner: look up what people search around some words, a page of the website or a department, in the
 * districts and languages chosen; see each idea's searches, season, competition and bid next to what the hospital already
 * has for it; and act on the ones picked (forecast a budget, add to a topic, write a brief, copy for Google Ads).
 */
export function KeywordPlanner({ editable, isAdmin, onTab, toast }: { editable: boolean; isAdmin: boolean; onTab: (t: string) => void; toast: (m: string) => void }) {
  const opts = useLoader(() => crm.get<Options>('/api/v1/keywords/planner/options'));
  const o = opts.data;
  const [mode, setMode] = useState<Mode>('words');
  const [words, setWords] = useState('');
  const [url, setUrl] = useState('');
  const [dept, setDept] = useState('');
  const [places, setPlaces] = useState<string[]>(['Bihar']);
  const [lang, setLang] = useState<Lang>('both');
  const [res, setRes] = useState<IdeasRes | null>(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState<string | null>(null);
  const [filters, setFilters] = useState({ gap: false, low: false, soon: false });
  const [sort, setSort] = useState<'searches' | 'cheap' | 'gap'>('searches');
  const [all, setAll] = useState(false);
  const [sel, setSel] = useState<Set<string>>(new Set());
  const [open, setOpen] = useState<Idea | null>(null);
  const [forecast, setForecast] = useState<Idea[] | null>(null);
  const [pick, setPick] = useState<{ kind: 'topic' | 'brief'; terms: string[] } | null>(null);
  const [copyBox, copy] = useCopy(toast);

  const run = useCallback(async (q: { mode: Mode; words: string; url: string; dept: string; places: string[]; lang: Lang }, refresh = false) => {
    setBusy(true); setErr(null);
    try {
      const r = await crm.post<IdeasRes>('/api/v1/keywords/planner/ideas', { mode: q.mode, words: q.words, url: q.url, department: q.dept, places: q.places, lang: q.lang, refresh });
      setRes(r); setSel(new Set()); setAll(false); setForecast(null);
    } catch (e) { setErr(friendlyError(e)); } finally { setBusy(false); }
  }, []);

  const submit = (refresh = false) => void run({ mode, words, url: url || o?.siteUrl || '', dept, places, lang }, refresh);
  const again = (q: Query) => {
    const w = q.seeds.join(', ');
    setMode(q.mode); setWords(q.mode === 'department' ? '' : w); setUrl(q.url ?? ''); setDept(q.dept ?? ''); setPlaces(q.places); setLang(q.lang);
    void run({ mode: q.mode, words: q.mode === 'department' ? '' : w, url: q.url ?? '', dept: q.dept ?? '', places: q.places, lang: q.lang });
  };
  const togglePlace = (p: string) => setPlaces((cur) => {
    if (p === 'Bihar') return ['Bihar'];
    const rest = cur.filter((x) => x !== 'Bihar');
    const next = rest.includes(p) ? rest.filter((x) => x !== p) : [...rest, p];
    return next.length === 0 ? ['Bihar'] : next;
  });

  const month = new Date().getMonth() + 1;
  const rows = useMemo(() => {
    let list = res?.ideas ?? [];
    if (filters.gap) list = list.filter((i) => i.position == null || i.position > 10);
    if (filters.low) list = list.filter((i) => i.competition === 'low');
    if (filters.soon) list = list.filter((i) => i.peaks.some((p) => p === (month % 12) + 1 || p === ((month + 1) % 12) + 1));
    const s = [...list];
    if (sort === 'cheap') s.sort((a, b) => (a.bidHigh ?? Infinity) - (b.bidHigh ?? Infinity) || b.searches - a.searches);
    if (sort === 'gap') s.sort((a, b) => (b.position == null || b.position > 10 ? b.searches : 0) - (a.position == null || a.position > 10 ? a.searches : 0));
    return s;
  }, [res, filters, sort, month]);
  const shown = all ? rows : rows.slice(0, 50);
  const picked = (res?.ideas ?? []).filter((i) => sel.has(i.text));
  const cur = res?.currency ?? o?.currency ?? 'INR';
  const fmt = money(cur);
  const bid = (i: Idea) => (i.bidLow == null && i.bidHigh == null ? '—' : `${fmt.format(i.bidLow ?? 0)} – ${fmt.format(i.bidHigh ?? i.bidLow ?? 0)}`);
  const toggle = (t: string) => setSel((s) => { const n = new Set(s); if (n.has(t)) n.delete(t); else n.add(t); return n; });
  const allShownPicked = shown.length > 0 && shown.every((i) => sel.has(i.text));

  const copyAdGroup = (terms: string[]) => void copy(terms.map((t) => `"${t}"`).join('\n'), 'Ad group keywords');
  const copyNegatives = (terms: string[]) => void copy(terms.map((t) => `[${t}]`).join('\n'), 'Negative keywords');

  if (opts.error) return <ErrorBox message={opts.error} onRetry={opts.reload} />;
  if (!o) return <Skeleton h={420} />;

  if (forecast) return <Forecast ideas={forecast} places={res?.places ?? places} lang={res?.lang ?? lang} currency={cur} onBack={() => setForecast(null)} onCopy={copyAdGroup} />;

  const placeLabel = (res?.places ?? []).join(', ') === 'Bihar' ? 'all of Bihar' : (res?.places ?? []).join(', ');
  const seedLabel = res ? (res.query.mode === 'department' ? `${res.query.dept}` : res.query.mode === 'page' ? res.query.url ?? '' : res.query.seeds.join(', ')) : '';

  return (
    <div className="kp">
      {!o.ready && (
        <div className="ld-banner"><span><strong>Keyword Planner isn&apos;t ready yet.</strong> {o.why} Answers already looked up in the last 30 days still open below.
          {isAdmin && <> <button type="button" className="wa-link" style={{ lineHeight: 'inherit' }} onClick={() => onTab('setup')}>Open Setup →</button></>}</span></div>
      )}

      <section className="crm-card kp-form" aria-labelledby="kp-find">
        <div className="kp-head">
          <h2 id="kp-find" className="crm-h2">Find keyword ideas</h2>
          <span className="crm-sub">From Google Ads Keyword Planner. Answers are kept for 30 days.</span>
        </div>

        <div className="kp-seg" role="radiogroup" aria-label="Start from">
          {([['words', 'Words'], ['page', 'A page on the website'], ['department', 'A department']] as [Mode, string][]).map(([k, l]) => (
            <button key={k} type="button" role="radio" aria-checked={mode === k} className={mode === k ? 'is-on' : ''} onClick={() => setMode(k)}>{l}</button>
          ))}
        </div>

        <form className="kp-fields" onSubmit={(e) => { e.preventDefault(); submit(); }}>
          {mode === 'department' ? (
            <label className="kp-field kp-wide">Department
              <select className="crm-select" value={dept} onChange={(e) => setDept(e.target.value)}>
                <option value="">Pick a department</option>
                {o.departments.map((d) => <option key={d} value={d}>{d}</option>)}
              </select>
              <span className="crm-sub">Uses the words of that department&apos;s topics in Keywords.</span>
            </label>
          ) : (
            <>
              {mode === 'page' && (
                <label className="kp-field kp-wide">Page address
                  <input className="crm-input" type="url" inputMode="url" value={url} placeholder={o.siteUrl ? `${o.siteUrl.replace(/\/$/, '')}/kidney-stone` : 'https://'} onChange={(e) => setUrl(e.target.value)} />
                </label>
              )}
              <label className="kp-field kp-wide">{mode === 'page' ? 'Words to steer it (optional)' : 'Words people might search (separate with commas)'}
                <input className="crm-input" value={words} placeholder="kidney stone, pathri, urologist" onChange={(e) => setWords(e.target.value)} />
              </label>
            </>
          )}
          <label className="kp-field">Language
            <select className="crm-select" value={lang} onChange={(e) => setLang(e.target.value as Lang)}>
              {LANGS.map((l) => <option key={l.key} value={l.key}>{l.label}</option>)}
            </select>
          </label>

          <fieldset className="kp-places">
            <legend>Where people search from</legend>
            <div className="kp-chips">
              {['Bihar', ...o.districts].map((p) => {
                const on = places.includes(p);
                return <button key={p} type="button" aria-pressed={on} className={`kp-chip${on ? ' is-on' : ''}`} onClick={() => togglePlace(p)}>{p === 'Bihar' ? 'All of Bihar' : p === 'Uttar Dinajpur' ? 'Uttar Dinajpur (WB)' : p}</button>;
              })}
            </div>
          </fieldset>

          <div className="kp-go">
            <button type="submit" className="crm-btn" disabled={busy}><Search size={15} aria-hidden /> {busy ? 'Asking Google…' : 'Find ideas'}</button>
            {res && <span className="crm-sub">{res.cached ? `Looked up ${dateLabel(res.at)}, kept until ${dateLabel(new Date(new Date(res.at).getTime() + res.keepDays * 864e5).toISOString())}` : 'Just looked up'}
              {res.cached && o.ready && <> · <button type="button" className="wa-link" onClick={() => submit(true)} disabled={busy}><RefreshCw size={12} aria-hidden /> Look up again</button></>}</span>}
          </div>
        </form>

        {o.recent.length > 0 && !res && (
          <div className="kp-recent">
            <span className="crm-sub">Recent:</span>
            {o.recent.map((r, i) => (
              <button key={i} type="button" className="kp-chip is-ghost" onClick={() => again(r.query)}>
                {r.query.mode === 'department' ? r.query.dept : r.query.mode === 'page' ? r.query.url : r.query.seeds.join(', ')} · {r.query.places.join(', ')} · {n0.format(r.count)} ideas
              </button>
            ))}
          </div>
        )}
      </section>

      {err && <ErrorBox message={err} />}
      {busy && !res && <Skeleton h={360} />}

      {res && (
        <section className="crm-card kp-res" aria-labelledby="kp-res">
          <div className="kp-head">
            <div>
              <h2 id="kp-res" className="crm-h2">{n0.format(res.total)} ideas for “{seedLabel}”</h2>
              <p className="crm-sub" style={{ margin: '4px 0 0' }}>Searches a month are Google&apos;s 12-month average for {placeLabel}{res.lang !== 'both' ? `, in ${res.lang === 'hi' ? 'Hindi' : 'English'}` : ''}.</p>
            </div>
            <div className="kp-tools">
              {([['gap', 'Not on Google’s first page'], ['low', 'Low competition'], ['soon', 'Busy in the next 2 months']] as [keyof typeof filters, string][]).map(([k, l]) => (
                <button key={k} type="button" aria-pressed={filters[k]} className={`kp-chip is-sm${filters[k] ? ' is-on' : ''}`} onClick={() => setFilters((f) => ({ ...f, [k]: !f[k] }))}>{l}</button>
              ))}
              <label className="kp-sort">Sort
                <select className="crm-select" value={sort} onChange={(e) => setSort(e.target.value as typeof sort)}>
                  <option value="searches">Most searched</option><option value="cheap">Cheapest click</option><option value="gap">Biggest gap</option>
                </select>
              </label>
            </div>
          </div>

          {rows.length === 0 ? <Empty title={res.total === 0 ? 'Google had no ideas for that' : 'Nothing matches these filters'} /> : (
            <div className="crm-table-wrap">
              <table className="crm-table kp-table">
                <thead>
                  <tr>
                    <th scope="col" className="kp-pick"><input type="checkbox" aria-label="Pick every idea shown" checked={allShownPicked}
                      onChange={() => setSel((s) => { const n = new Set(s); shown.forEach((i) => (allShownPicked ? n.delete(i.text) : n.add(i.text))); return n; })} /></th>
                    <th scope="col">Search term</th>
                    <th scope="col" className="wb-num">Searches / month</th>
                    <th scope="col">Last 12 months</th>
                    <th scope="col">Busiest</th>
                    <th scope="col">Competition</th>
                    <th scope="col" className="wb-num">Top-of-page bid</th>
                    <th scope="col">Where we stand</th>
                  </tr>
                </thead>
                <tbody>
                  {shown.map((i) => (
                    <tr key={i.text} className={sel.has(i.text) ? 'is-picked' : undefined}>
                      <td className="kp-pick"><input type="checkbox" aria-label={`Pick ${i.text}`} checked={sel.has(i.text)} onChange={() => toggle(i.text)} /></td>
                      <td><button type="button" className="kp-term" onClick={() => setOpen(i)}>{i.text}</button>{i.topic && <span className="kp-topic">{i.topic.name}</span>}</td>
                      <td className="wb-num"><strong>{n0.format(i.searches)}</strong></td>
                      <td><Spark values={i.months} label={`Searches over 12 months, busiest ${peakText(i.peaks)}`} /></td>
                      <td>{peakText(i.peaks)}</td>
                      <td className={i.competition === 'high' ? 'kp-high' : undefined}>{COMP[i.competition]}</td>
                      <td className="wb-num">{bid(i)}</td>
                      <td><span className="kp-flags">{flagsOf(i).map((f) => <span key={f.text} className={`kp-flag is-${f.tone}`}>{f.text}</span>)}</span></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          {rows.length > 50 && <button type="button" className="crm-btn is-ghost is-sm" style={{ alignSelf: 'flex-start' }} onClick={() => setAll((a) => !a)}>{all ? 'Show fewer' : `Show all ${n0.format(rows.length)}`}</button>}
        </section>
      )}

      {picked.length > 0 && (
        <div className="kp-bar" role="region" aria-label="Picked search terms">
          <span><strong>{picked.length} picked</strong> · {n0.format(picked.reduce((a, i) => a + i.searches, 0))} searches a month</span>
          <span className="kp-bar-gap" />
          <button type="button" className="kp-bar-main" onClick={() => setForecast(picked)}>Forecast a budget</button>
          {editable && <button type="button" onClick={() => setPick({ kind: 'topic', terms: picked.map((i) => i.text) })}>Add to a topic</button>}
          {editable && <button type="button" onClick={() => setPick({ kind: 'brief', terms: picked.map((i) => i.text) })}>Content brief</button>}
          <button type="button" onClick={() => copyAdGroup(picked.map((i) => i.text))}>Copy as ad group</button>
          <button type="button" onClick={() => copyNegatives(picked.map((i) => i.text))}>Copy as negatives</button>
          <button type="button" aria-label="Clear the picked terms" onClick={() => setSel(new Set())}>Clear</button>
        </div>
      )}

      {open && res && (
        <IdeaDetail idea={open} lang={res.lang} currency={cur} related={(res.ideas).filter((x) => x.text !== open.text && x.text.split(' ').some((w) => w.length > 3 && open.text.split(' ').includes(w))).slice(0, 6)}
          editable={editable} onClose={() => setOpen(null)} onOpen={setOpen} onForecast={() => { setForecast([open]); setOpen(null); }}
          onPick={(kind) => { setPick({ kind, terms: [open.text] }); setOpen(null); }} onCopy={() => copyAdGroup([open.text])} />
      )}
      {pick && <TopicPick kind={pick.kind} terms={pick.terms} topics={o.topics} onClose={() => setPick(null)} toast={toast} onDone={() => { setPick(null); setSel(new Set()); if (res) void run({ mode: res.query.mode, words: res.query.mode === 'department' ? '' : res.query.seeds.join(', '), url: res.query.url ?? '', dept: res.query.dept ?? '', places: res.places, lang: res.lang }); }} />}
      {copyBox}
    </div>
  );
}

// ─── One idea ───────────────────────────────────────────────────────────────────────────────────────────

interface IdeaRes {
  at: string; cached: boolean; text: string;
  bihar: { searches: number; competition: string; bidLow: number | null; bidHigh: number | null; months: number[]; monthKeys: string[]; peaks: number[] } | null;
  districts: { district: string; searches: number; months: number[] }[];
  standing: { position: number | null; impressions: number; clicks: number; adClicks: number; adCost: number; gbpViews: number; chats: number; topic: { id: string; name: string | null } | null };
}

function IdeaDetail({ idea, lang, currency, related, editable, onClose, onOpen, onForecast, onPick, onCopy }: {
  idea: Idea; lang: Lang; currency: string; related: Idea[]; editable: boolean; onClose: () => void; onOpen: (i: Idea) => void;
  onForecast: () => void; onPick: (k: 'topic' | 'brief') => void; onCopy: () => void;
}) {
  const [d, setD] = useState<IdeaRes | null>(null);
  const [err, setErr] = useState<string | null>(null);
  useEffect(() => {
    let live = true;
    const t = setTimeout(() => {
      setD(null); setErr(null);
      crm.get<IdeaRes>(`/api/v1/keywords/planner/idea?text=${encodeURIComponent(idea.text)}&lang=${lang}`)
        .then((r) => { if (live) setD(r); }).catch((e) => { if (live) setErr(friendlyError(e)); });
    }, 0);
    return () => { live = false; clearTimeout(t); };
  }, [idea.text, lang]);

  const fmt = money(currency);
  const months = d?.bihar?.months.length ? d.bihar.months : idea.months;
  const keys = d?.bihar?.monthKeys ?? [];
  const peaks = new Set(d?.bihar?.peaks ?? idea.peaks);
  const max = Math.max(1, ...months);
  const dmax = Math.max(1, ...(d?.districts ?? []).map((x) => x.searches));
  const s = d?.standing;
  const nothing = s ? s.position == null && s.adClicks === 0 && (s.gbpViews ?? 0) === 0 : idea.position == null && idea.adClicks === 0;

  return (
    <Modal title={idea.text} onClose={onClose} wide actions={
      <>
        {editable && <button type="button" className="crm-btn" onClick={() => onPick('brief')}>Write a content brief</button>}
        {editable && <button type="button" className="crm-btn is-secondary" onClick={() => onPick('topic')}>Add to a topic</button>}
        <button type="button" className="crm-btn is-secondary" onClick={onForecast}>Forecast a budget</button>
        <button type="button" className="crm-btn is-secondary" onClick={onCopy}>Copy for an ad group</button>
      </>
    }>
      <div className="kp-detail">
        <div className="kp-kpis">
          <div><strong>{n0.format(d?.bihar?.searches ?? idea.searches)}</strong><span>searches a month{d?.bihar ? ' in Bihar' : ''}</span></div>
          <div><strong>{COMP[d?.bihar?.competition ?? idea.competition] ?? '—'}</strong><span>competition for ads</span></div>
          <div><strong>{idea.bidHigh == null ? '—' : `${fmt.format(idea.bidLow ?? 0)} – ${fmt.format(idea.bidHigh)}`}</strong><span>top-of-page bid</span></div>
        </div>

        <section aria-labelledby="kp-months">
          <div className="kp-row-head"><h3 id="kp-months">Searches month by month</h3><span className="crm-sub">Busiest {peakText([...peaks])}.{peaks.size > 0 ? ' Pages take 6–10 weeks to show, so start before then.' : ''}</span></div>
          <div className="kp-bars" role="img" aria-label={`Monthly searches, busiest ${peakText([...peaks])}`}>
            {months.map((v, i) => {
              const m = keys[i] ? Number(keys[i].slice(5)) : 0;
              return (
                <div key={i} className="kp-barcol" title={`${keys[i] ? MONTH[m - 1] : ''} ${n0.format(v)}`}>
                  <span>{v >= 1000 ? `${(v / 1000).toFixed(1)}k` : v}</span>
                  <i className={m && peaks.has(m) ? 'is-peak' : undefined} style={{ height: `${Math.round((v / max) * 100)}%` }} />
                  <em>{keys[i] ? MONTH[m - 1] : ''}</em>
                </div>
              );
            })}
          </div>
        </section>

        <section aria-labelledby="kp-dist">
          <h3 id="kp-dist">By district</h3>
          {err ? <ErrorBox message={err} /> : !d ? <Skeleton h={150} /> : d.districts.length === 0 ? <p className="crm-sub">Google had no district numbers for it.</p> : (
            <table className="crm-table kp-dtable">
              <thead><tr><th scope="col">District</th><th scope="col" className="wb-num">Searches / month</th><th scope="col">Share</th></tr></thead>
              <tbody>
                {d.districts.map((x) => (
                  <tr key={x.district}><td>{x.district}</td><td className="wb-num"><strong>{n0.format(x.searches)}</strong></td>
                    <td><span className="gs-share kp-share" aria-hidden><span style={{ width: `${(x.searches / dmax) * 100}%` }} /></span></td></tr>
                ))}
              </tbody>
            </table>
          )}
        </section>

        <section aria-labelledby="kp-stand">
          <h3 id="kp-stand">Where the hospital stands</h3>
          <div className="kp-stand">
            <div><span>Google Search</span><strong>{(s?.position ?? idea.position) != null ? `Position ${Math.round((s?.position ?? idea.position)!)}` : 'Not ranking'}</strong>
              <em>{(s?.impressions ?? idea.impressions) > 0 ? `Shown ${n0.format(s?.impressions ?? idea.impressions)} times, ${n0.format(s?.clicks ?? idea.clicks)} clicks in 90 days.` : 'No page of ours has been shown for it in 90 days.'}</em></div>
            <div><span>Google Ads</span><strong>{(s?.adClicks ?? idea.adClicks) > 0 ? `${n0.format(s?.adClicks ?? idea.adClicks)} clicks` : 'Not bought'}</strong>
              <em>{(s?.adClicks ?? idea.adClicks) > 0 ? `${fmt.format(s?.adCost ?? idea.adCost)} spent in 90 days.` : 'No ad has shown for it yet.'}</em></div>
            <div><span>Google listing</span><strong>{(s?.gbpViews ?? idea.gbpViews) > 0 ? `Shown ${n0.format(s?.gbpViews ?? idea.gbpViews)} times` : 'Not shown'}</strong>
              <em>{(s?.gbpViews ?? idea.gbpViews) > 0 ? 'On Search and Maps, last 3 months.' : 'The listing hasn’t appeared for this search.'}</em></div>
          </div>
          {s && s.chats > 0 && <p className="crm-sub">{n0.format(s.chats)} WhatsApp messages used these words in 90 days.</p>}
          {s?.topic?.name && <p className="crm-sub">In the topic <strong>{s.topic.name}</strong> in Keywords.</p>}
          {nothing && idea.searches > 0 && <p className="kp-hint">{idea.competition === 'low' ? 'Cheap to advertise and the hospital doesn’t show for it yet. ' : 'The hospital doesn’t show for it yet. '}A page that answers it{lang === 'hi' || idea.lang !== 'en' ? ' in Hindi' : ''}{peaks.size > 0 ? `, live before ${peakText([...peaks]).split(' – ')[0]},` : ''} could catch these searches.</p>}
        </section>

        {related.length > 0 && (
          <section aria-labelledby="kp-rel">
            <h3 id="kp-rel">Searched alongside it</h3>
            <div className="kp-chips">{related.map((r) => <button key={r.text} type="button" className="kp-chip is-ghost" onClick={() => onOpen(r)}>{r.text} · {n0.format(r.searches)}</button>)}</div>
          </section>
        )}
      </div>
    </Modal>
  );
}

// ─── Add to a topic / content brief ─────────────────────────────────────────────────────────────────────

function TopicPick({ kind, terms, topics, onClose, onDone, toast }: { kind: 'topic' | 'brief'; terms: string[]; topics: Topic[]; onClose: () => void; onDone: () => void; toast: (m: string) => void }) {
  const [topic, setTopic] = useState('');
  const [busy, setBusy] = useState(false);
  const [brief, setBrief] = useState<string | null>(null);
  const [copyBox, copy] = useCopy(toast);
  const go = async () => {
    if (!topic) return;
    setBusy(true);
    try {
      await crm.post('/api/v1/keywords/list', { text: terms.join('\n'), topicId: topic });
      if (kind === 'brief') {
        const r = await crm.post<{ brief: string }>(`/api/v1/keywords/topics/${topic}/brief`);
        setBrief(r.brief);
        toast('Brief saved to Keywords → Plan.');
      } else { toast(`${terms.length === 1 ? 'Added' : `${terms.length} terms added`} to the topic.`); onDone(); }
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  if (brief) {
    return (
      <Modal title="Content brief" onClose={onDone} wide actions={<><button type="button" className="crm-btn is-secondary" onClick={() => void copy(brief, 'Brief')}>Copy</button><button type="button" className="crm-btn" onClick={onDone}>Done</button></>}>
        <p className="crm-sub" style={{ marginTop: 0 }}>Saved as a page at the brief stage in Keywords → Plan.</p>
        <pre className="kp-brief">{brief}</pre>
        {copyBox}
      </Modal>
    );
  }
  const groups = Array.from(new Set(topics.map((t) => t.department || 'Other')));
  return (
    <Modal title={kind === 'brief' ? 'Write a content brief' : 'Add to a topic'} onClose={onClose}
      actions={<><button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button><button type="button" className="crm-btn" disabled={!topic || busy} onClick={() => void go()}>{busy ? 'Saving…' : kind === 'brief' ? 'Add and write the brief' : 'Add'}</button></>}>
      <p className="crm-sub" style={{ marginTop: 0 }}>{terms.length === 1 ? `“${terms[0]}”` : `${terms.length} search terms`} will be added to the topic{kind === 'brief' ? ', then a page brief is written from all of the topic’s words.' : ', so they count in its demand and its plan.'}</p>
      <label className="kp-field">Topic
        <select className="crm-select" value={topic} onChange={(e) => setTopic(e.target.value)}>
          <option value="">Pick a topic</option>
          {groups.map((g) => <optgroup key={g} label={g}>{topics.filter((t) => (t.department || 'Other') === g).map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}</optgroup>)}
        </select>
      </label>
    </Modal>
  );
}

// ─── Forecast ───────────────────────────────────────────────────────────────────────────────────────────

interface ForecastRes {
  at: string; cached: boolean; currency: string; days: number; start: string; end: string; budget: number;
  forecast: { impressions?: number; clicks?: number; ctr?: number; cost?: number; cpc?: number; conversions?: number };
  rates: { leadRate: number; leadRateOwn: boolean; patientRate: number; patientRateOwn: boolean; visits: number; leads: number; came: number };
  compare: { key: string; label: string; spend: number; came: number; perPatient: number | null }[];
}
type Match = 'exact' | 'phrase' | 'broad';
const BUDGETS = [300, 500, 1000, 2000];

function Forecast({ ideas, places, lang, currency, onBack, onCopy }: { ideas: Idea[]; places: string[]; lang: Lang; currency: string; onBack: () => void; onCopy: (t: string[]) => void }) {
  const [kws, setKws] = useState(() => ideas.map((i) => ({ text: i.text, match: 'phrase' as Match, maxCpc: i.bidHigh ? Math.ceil(i.bidHigh) : 30 })));
  const [budget, setBudget] = useState(500);
  const [custom, setCustom] = useState('');
  const [res, setRes] = useState<ForecastRes | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [rates, setRates] = useState<{ lead: string; patient: string } | null>(null);

  const ask = useCallback(async (b: number, list: typeof kws) => {
    setBusy(true); setErr(null);
    try {
      const r = await crm.post<ForecastRes>('/api/v1/keywords/planner/forecast', { keywords: list, places, lang, dailyBudget: b });
      setRes(r);
      setRates((cur) => cur ?? { lead: String(r.rates.leadRate), patient: String(r.rates.patientRate) });
    } catch (e) { setErr(friendlyError(e)); } finally { setBusy(false); }
  }, [places, lang]);
  // The first forecast, for the starting budget.
  const [first] = useState(() => ({ b: 500, k: kws }));
  useEffect(() => { const t = setTimeout(() => void ask(first.b, first.k), 0); return () => clearTimeout(t); }, [ask, first]);

  const pickBudget = (b: number) => { setBudget(b); setCustom(''); void ask(b, kws); };
  const fmt = money(res?.currency ?? currency);
  const f = res?.forecast;
  const clicks = f?.clicks ?? 0;
  const leadRate = Number(rates?.lead ?? res?.rates.leadRate ?? 0) / 100;
  const patientRate = Number(rates?.patient ?? res?.rates.patientRate ?? 0) / 100;
  const leads = clicks * leadRate;
  const patients = leads * patientRate;
  const range = (x: number) => {
    if (x <= 0) return '0';
    const lo = Math.floor(x * 0.8), hi = Math.max(1, Math.ceil(x * 1.2));
    return lo === hi ? n0.format(lo) : `${n0.format(lo)} – ${n0.format(hi)}`;
  };
  const perPatient = patients > 0 && f?.cost ? f.cost / patients : null;
  const compare = [
    { key: 'forecast', label: 'Google Ads, forecast', sub: `${ideas.length} search ${ideas.length === 1 ? 'term' : 'terms'}`, v: perPatient, tone: 'is-forecast' },
    ...(res?.compare ?? []).map((c) => ({ key: c.key, label: c.key === 'google_ads' ? 'Google Ads, actual' : c.label, sub: c.perPatient == null ? (c.spend > 0 ? 'no patients counted yet' : 'no spend yet') : `actual, last 90 days · ${n0.format(c.came)} patients`, v: c.perPatient, tone: `is-${c.key}` })),
  ];
  const cmax = Math.max(1, ...compare.map((c) => c.v ?? 0));

  return (
    <div className="kp">
      <div className="kp-head">
        <div>
          <button type="button" className="wa-link" onClick={onBack}><ArrowLeft size={14} aria-hidden /> Back to ideas</button>
          <h2 className="crm-h2" style={{ margin: '6px 0 0' }}>What would a daily budget buy?</h2>
          <p className="crm-sub" style={{ margin: '4px 0 0' }}>Google&apos;s forecast for the next 30 days in {places.join(', ') === 'Bihar' ? 'all of Bihar' : places.join(', ')}, turned into leads and patients with the hospital&apos;s own rates.</p>
        </div>
        <button type="button" className="crm-btn is-secondary" onClick={() => onCopy(kws.map((k) => k.text))}>Copy as ad group</button>
      </div>

      <div className="kp-fc">
        <section className="crm-card kp-fc-in" aria-labelledby="kp-terms">
          <h3 id="kp-terms">{kws.length} search {kws.length === 1 ? 'term' : 'terms'}</h3>
          <div className="crm-table-wrap">
            <table className="crm-table">
              <thead><tr><th scope="col">Term</th><th scope="col">Match</th><th scope="col" className="wb-num">Highest bid</th></tr></thead>
              <tbody>
                {kws.map((k, i) => (
                  <tr key={k.text}>
                    <td>{k.text}</td>
                    <td><select className="crm-select kp-mini" aria-label={`Match type for ${k.text}`} value={k.match} onChange={(e) => setKws((l) => l.map((x, j) => (j === i ? { ...x, match: e.target.value as Match } : x)))}>
                      <option value="exact">Exact</option><option value="phrase">Phrase</option><option value="broad">Broad</option></select></td>
                    <td className="wb-num"><input className="crm-input kp-mini kp-num" type="number" min={1} inputMode="decimal" aria-label={`Highest bid for ${k.text}`} value={k.maxCpc}
                      onChange={(e) => setKws((l) => l.map((x, j) => (j === i ? { ...x, maxCpc: Number(e.target.value) || 1 } : x)))} /></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <fieldset className="kp-places">
            <legend>Daily budget</legend>
            <div className="kp-chips">
              {BUDGETS.map((b) => <button key={b} type="button" aria-pressed={budget === b && !custom} className={`kp-chip${budget === b && !custom ? ' is-on' : ''}`} onClick={() => pickBudget(b)}>{fmt.format(b)}</button>)}
              <form className="kp-custom" onSubmit={(e) => { e.preventDefault(); const b = Number(custom); if (b >= 50) { setBudget(b); void ask(b, kws); } }}>
                <label><span className="crm-sr">Another daily budget</span><input className="crm-input kp-mini kp-num" type="number" min={50} inputMode="numeric" placeholder="Other" value={custom} onChange={(e) => setCustom(e.target.value)} /></label>
              </form>
            </div>
            <span className="crm-sub">About {fmt.format(budget * 30)} over 30 days.</span>
          </fieldset>
          <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => void ask(budget, kws)}>{busy ? 'Asking Google…' : 'Update forecast'}</button>
        </section>

        <section className="crm-card kp-fc-out" aria-labelledby="kp-out" aria-busy={busy}>
          <h3 id="kp-out">Next 30 days at {fmt.format(res?.budget ?? budget)} a day</h3>
          {err ? <ErrorBox message={err} /> : !res ? <Skeleton h={220} /> : (
            <>
              <div className="kp-kpis is-four">
                <div><span>Clicks</span><strong>{range(clicks)}</strong><em>Google forecast</em></div>
                <div><span>Average cost per click</span><strong>{f?.cpc ? fmt.format(f.cpc) : '—'}</strong><em>{f?.cost ? `${fmt.format(f.cost)} spent in all` : 'Google forecast'}</em></div>
                <div className="is-own"><span>Leads</span><strong>{range(leads)}</strong>
                  <em><label>at <input className="kp-rate" type="number" min={0} max={100} step={0.1} aria-label="Leads per 100 visits" value={rates?.lead ?? ''} onChange={(e) => setRates((r) => ({ lead: e.target.value, patient: r?.patient ?? '' }))} />% of visits</label></em></div>
                <div className="is-own"><span>Patients</span><strong>{range(patients)}</strong>
                  <em><label>at <input className="kp-rate" type="number" min={0} max={100} step={1} aria-label="Patients per 100 leads" value={rates?.patient ?? ''} onChange={(e) => setRates((r) => ({ lead: r?.lead ?? '', patient: e.target.value }))} />% of leads</label></em></div>
              </div>
              <p className="crm-sub" style={{ margin: 0 }}>
                {res.rates.leadRateOwn ? `Leads use the website's last 90 days: ${n0.format(res.rates.leads)} enquiries from ${n0.format(res.rates.visits)} visits.` : 'There aren’t enough website visits and enquiries yet to work out your own rate, so leads start at a typical 4%. Change it if you know better.'}
                {' '}{res.rates.patientRateOwn ? `Patients use ${n0.format(res.rates.came)} of those ${n0.format(res.rates.leads)} who came.` : 'Patients start at 30% of leads until NexMarket has enough of your own.'}
                {' '}Ranges are ±20%, because forecasts move with competition.
              </p>

              <div className="kp-compare">
                <h3>Cost per patient, forecast against what you really pay</h3>
                {compare.map((c) => (
                  <div key={c.key} className="kp-cmp-row">
                    <span>{c.label}<em>{c.sub}</em></span>
                    <span className="kp-cmp-track" aria-hidden><i className={c.tone} style={{ width: c.v ? `${(c.v / cmax) * 100}%` : 0 }} /></span>
                    <strong>{c.v == null ? '—' : fmt.format(c.v)}</strong>
                  </div>
                ))}
              </div>
            </>
          )}
        </section>
      </div>
    </div>
  );
}
