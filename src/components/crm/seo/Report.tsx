'use client';

import { Copy } from 'lucide-react';
import { Pill, useCopy } from '@/components/crm/ui';
import { doc, practice } from '@/lib/crm/access';

export interface ReportData {
  month: string; from: string; to: string; partial: boolean; comparedDays: number; scoreStart?: number | null; scoreEnd?: number | null;
  parts?: { label: string; score: number; max: number; measured: boolean }[] | null;
  figures: { label: string; now: number; before: number; lowerIsBetter: boolean }[];
  reviews: { count: number; stars?: number | null; replied: number };
  ranks: { label: string; town: string; now: number; before: number; change: number }[];
  listing: { ok: number; total: number; toFix: string[] };
  directories: { site: string; status: string; note?: string | null }[];
  mentions: { title: string; url: string; kind: string; links: boolean }[];
  ai: { asked: number; named: number; engines: string[]; wrong: { engine: string; wrong: string }[] };
  todosDone: number; slowPages: string[];
}

export const monthText = (m: string) => new Date(`${m}-01T00:00:00`).toLocaleDateString('en-IN', { month: 'long', year: 'numeric' });
const fmt = (n: number) => (Number.isInteger(n) ? n.toLocaleString('en-IN') : n.toFixed(1));
function change(now: number, before: number, lowerIsBetter: boolean) {
  if (before === 0) return now === 0 ? { text: 'same', tone: '' } : { text: 'new', tone: 'ws-up' };
  const pct = Math.round(((now - before) / before) * 100);
  const good = lowerIsBetter ? now < before : now > before;
  return { text: pct === 0 ? 'same' : `${pct > 0 ? '▲' : '▼'} ${Math.abs(pct)}%`, tone: pct === 0 ? '' : good ? 'ws-up' : 'ws-down' };
}

/** The report as plain text, to paste into WhatsApp or an email. */
function asText(r: ReportData) {
  const lines = [`SEO report for ${practice().doctor || practice().hospital}: ${monthText(r.month)}${r.partial ? ` (so far, to ${r.to})` : ''}`];
  if (r.scoreEnd != null) lines.push(`SEO score: ${r.scoreStart ?? r.scoreEnd} at the start, ${r.scoreEnd} now (out of 100).`);
  lines.push('', `Against the same ${r.comparedDays} days of the month before:`);
  r.figures.forEach((f) => lines.push(`- ${f.label}: ${fmt(f.now)} (${fmt(f.before)} before)`));
  if (r.ranks.length) { lines.push('', 'Searches that moved (place in Google, lower is better):'); r.ranks.forEach((x) => lines.push(`- ${x.label}: ${x.before} → ${x.now}`)); }
  lines.push('', `Google listing: ${r.listing.ok} of ${r.listing.total} items in order${r.listing.toFix.length ? `; to fix: ${r.listing.toFix.join(', ')}` : ''}.`);
  lines.push(`Reviews: ${r.reviews.count} new${r.reviews.stars ? `, ${r.reviews.stars} stars on average` : ''}, ${r.reviews.replied} replied.`);
  const dirs = r.directories.filter((d) => d.status !== 'correct');
  lines.push(`Directories: ${r.directories.length - dirs.length} of ${r.directories.length} correct${dirs.length ? `; to fix: ${dirs.map((d) => `${d.site} (${d.status})`).join(', ')}` : ''}.`);
  if (r.mentions.length) lines.push(`New pages naming ${doc()}: ${r.mentions.length} (${r.mentions.filter((m) => m.links).length} link to the website).`);
  if (r.ai.asked) lines.push(`AI answers: ${r.ai.named} of ${r.ai.asked} name ${doc()}.`);
  if (r.slowPages.length) lines.push(`Slow on phones: ${r.slowPages.join(', ')}.`);
  lines.push(`To-do items finished this month: ${r.todosDone}.`);
  return lines.join('\n');
}

/** The monthly SEO report, on screen and as text to share. */
export function SeoReportView({ data, toast }: { data: ReportData; toast: (m: string) => void }) {
  const [copyEl, copy] = useCopy(toast);
  const r = data;
  return (
    <div className="seo-today">
      <section className="crm-card ws-card">
        <div className="ws-card-head">
          <h2 className="ws-h2">{monthText(r.month)} {r.partial && <span className="crm-sub">so far, figures to {new Date(`${r.to}T00:00:00`).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}</span>}</h2>
          <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(asText(r), 'Report')}><Copy size={14} aria-hidden /> Copy as text</button>
        </div>
        <div className="seo-figs">
          <div><strong>{r.scoreEnd ?? '–'}</strong><span>SEO score{r.scoreStart != null && r.scoreEnd != null && r.scoreStart !== r.scoreEnd ? ` (${r.scoreStart} at the start)` : ''}</span></div>
          {r.figures.map((f) => {
            const c = change(f.now, f.before, f.lowerIsBetter);
            return <div key={f.label}><strong>{fmt(f.now)}</strong><span>{f.label} <span className={c.tone}>{c.text}</span></span></div>;
          })}
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>Compared with the same {r.comparedDays} days of the month before. Google&apos;s figures arrive 2 to 5 days late.</p>
      </section>

      {r.parts && (
        <section className="crm-card ws-card" aria-label="Score parts">
          <h2 className="ws-h2">Score by part</h2>
          <ul className="seo-parts">{r.parts.map((p) => (
            <li key={p.label}><div className="seo-part-head"><span>{p.label}</span><span className="crm-sub">{p.measured ? `${Math.round(p.score)} / ${p.max}` : 'not measured'}</span></div>
              <div className="seo-meter"><span style={{ width: `${p.measured ? (p.score / p.max) * 100 : 0}%` }} /></div></li>
          ))}</ul>
        </section>
      )}

      <section className="crm-card ws-card" aria-label="Searches that moved">
        <h2 className="ws-h2">Searches that moved</h2>
        {r.ranks.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>No target search moved by a place or more.</p> : (
          <div className="crm-table-wrap"><table className="crm-table">
            <thead><tr><th>Search</th><th>Town</th><th>Month before</th><th>This month</th><th>Change</th></tr></thead>
            <tbody>{r.ranks.map((x) => (
              <tr key={x.label}><td>{x.label}</td><td>{x.town}</td><td className="ws-num">{x.before}</td><td className="ws-num">{x.now}</td>
                <td className="ws-num">{x.change > 0 ? <span className="ws-up">▲ {x.change}</span> : <span className="ws-down">▼ {-x.change}</span>}</td></tr>
            ))}</tbody>
          </table></div>
        )}
      </section>

      <section className="crm-card ws-card" aria-label="Listing, directories and mentions">
        <h2 className="ws-h2">Listing, directories and mentions</h2>
        <ul className="seo-alerts">
          <li><Pill tone={r.listing.toFix.length ? 'warn' : 'ok'}>Listing</Pill> {r.listing.ok} of {r.listing.total} items in order{r.listing.toFix.length ? `; to fix: ${r.listing.toFix.join(', ')}` : ''}.</li>
          <li><Pill tone="info">Reviews</Pill> {r.reviews.count} new{r.reviews.stars ? `, ${r.reviews.stars} stars on average` : ''}; {r.reviews.replied} replied.</li>
          <li><Pill tone={r.directories.some((d) => d.status !== 'correct') ? 'warn' : 'ok'}>Directories</Pill> {r.directories.filter((d) => d.status === 'correct').length} of {r.directories.length} correct{r.directories.filter((d) => d.status !== 'correct').length ? `; ${r.directories.filter((d) => d.status !== 'correct').map((d) => `${d.site} (${d.status})`).join(', ')}` : ''}.</li>
          <li><Pill tone="info">Mentions</Pill> {r.mentions.length} new pages naming {doc()} or the hospital, {r.mentions.filter((m) => m.links).length} linking to the website.</li>
          <li><Pill tone={r.ai.asked && r.ai.named < r.ai.asked / 2 ? 'warn' : 'info'}>AI answers</Pill> {r.ai.asked ? `${r.ai.named} of ${r.ai.asked} answers name ${doc()}` : 'not checked this month'}{r.ai.wrong.length ? `; ${r.ai.wrong.length} with a wrong fact` : ''}.</li>
          {r.slowPages.length > 0 && <li><Pill tone="warn">Speed</Pill> Slow on phones: {r.slowPages.join(', ')}.</li>}
          <li><Pill tone="ok">Done</Pill> {r.todosDone} to-do items finished this month.</li>
        </ul>
      </section>
      {copyEl}
    </div>
  );
}
