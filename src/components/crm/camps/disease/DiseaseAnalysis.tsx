'use client';

import { useState } from 'react';
import { Archive, ChevronLeft, Lightbulb } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Pill, Skeleton, friendlyError, useLoader, type Tone } from '@/components/crm/ui';
import { Markdown } from '@/components/crm/Markdown';

interface Opp { id: string; title: string; kind: string; evidence: string; action: string; priority: string; effort: string; status: string; owner?: string | null }
interface Figure { label: string; value: string; note?: string | null }
interface Report {
  id: string; title: string; scope: string; from?: string | null; to?: string | null; district?: string | null; records: number; people: number;
  summary: string; figures: Figure[]; body: string; opportunities: Opp[]; limits?: string | null; status: string; createdByName: string; createdAt: string; updatedAt: string;
}
interface OpenOpp { reportId: string; report: string; id: string; title: string; kind: string; priority: string; effort: string; status: string; owner?: string | null }
interface Res { items: Report[]; kinds: string[]; statuses: string[]; open: OpenOpp[] }

const KIND: Record<string, string> = {
  camp: 'Camp', service: 'Service', screening: 'Screening', content: 'Content', outreach: 'Outreach', partnership: 'Partnership', staffing: 'Staffing', research: 'Research',
};
const PRIORITY: Record<string, Tone> = { high: 'bad', medium: 'warn', low: 'neutral' };
const STATUS: Record<string, { l: string; tone: Tone }> = {
  idea: { l: 'Idea', tone: 'neutral' }, planned: { l: 'Planned', tone: 'info' }, doing: { l: 'Doing', tone: 'accent' }, done: { l: 'Done', tone: 'ok' }, dropped: { l: 'Dropped', tone: 'neutral' },
};
const day = (d?: string | null) => (d ? new Date(`${d}T00:00:00`).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' }) : '');

/**
 * Analysis: written readings of the disease register (by camp, place, age, gender and month) and the opportunities each
 * points to, tracked from idea to done. Written through the Claude connector or by the team; counts only, never names.
 */
export function DiseaseAnalysis({ editable, toast }: { editable: boolean; toast: (m: string) => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<Res>('/api/v1/camps/disease/reports'), []);
  const [open, setOpen] = useState<string | null>(null);

  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={420} />;
  if (!data) return null;

  const move = async (reportId: string, oppId: string, status: string) => {
    try { await crm.post(`/api/v1/camps/disease/reports/${reportId}/opportunities/${oppId}`, { status }); await reload(); }
    catch (e) { toast(friendlyError(e)); }
  };

  const r = open ? data.items.find((x) => x.id === open) : null;
  if (r) {
    return (
      <article className="da-report">
        <button type="button" className="crm-btn is-ghost is-sm" onClick={() => setOpen(null)}><ChevronLeft size={15} aria-hidden /> All analyses</button>
        <header>
          <h2 className="da-title">{r.title}</h2>
          <span className="crm-sub">{r.scope}{r.from ? ` · ${day(r.from)}${r.to && r.to !== r.from ? ` to ${day(r.to)}` : ''}` : ''}{r.people ? ` · ${r.people} people` : ''}{r.records ? `, ${r.records} records` : ''} · by {r.createdByName}, {new Date(r.updatedAt).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}</span>
        </header>
        {r.figures.length > 0 && (
          <div className="crm-kpis">
            {r.figures.map((f) => (
              <div key={f.label} className="crm-card crm-kpi"><span className="crm-kpi-label">{f.label}</span><span className="crm-kpi-value">{f.value}</span>{f.note && <span className="crm-sub">{f.note}</span>}</div>
            ))}
          </div>
        )}
        <section className="crm-card da-summary"><p>{r.summary}</p></section>

        {r.opportunities.length > 0 && (
          <section className="crm-card">
            <h3 className="da-h"><Lightbulb size={16} aria-hidden /> Opportunities</h3>
            <div className="da-opps">
              {r.opportunities.map((o) => (
                <div key={o.id} className="da-opp">
                  <div className="da-opp-head">
                    <strong>{o.title}</strong>
                    <Pill tone={PRIORITY[o.priority] ?? 'neutral'}>{o.priority} priority</Pill>
                    <Pill tone="neutral">{KIND[o.kind] ?? o.kind} · {o.effort} effort</Pill>
                    <span style={{ flex: 1 }} />
                    {editable ? (
                      <select className="crm-select da-status" value={o.status} aria-label="Where it stands" onChange={(e) => void move(r.id, o.id, e.target.value)}>
                        {data.statuses.map((s) => <option key={s} value={s}>{STATUS[s]?.l ?? s}</option>)}
                      </select>
                    ) : <Pill tone={STATUS[o.status]?.tone ?? 'neutral'}>{STATUS[o.status]?.l ?? o.status}</Pill>}
                  </div>
                  <p><span className="da-label">What the data shows:</span> {o.evidence}</p>
                  <p><span className="da-label">What to do:</span> {o.action}</p>
                  {o.owner && <span className="crm-sub">Owner: {o.owner}</span>}
                </div>
              ))}
            </div>
          </section>
        )}

        <section className="crm-card"><Markdown text={r.body} className="da-body" /></section>
        {r.limits && <section className="crm-card da-limits"><h3 className="da-h">What this data can&apos;t tell</h3><Markdown text={r.limits} /></section>}
        {editable && (
          <button type="button" className="crm-btn is-ghost is-sm" style={{ alignSelf: 'flex-start' }}
            onClick={async () => { try { await crm.post(`/api/v1/camps/disease/reports/${r.id}/archive`); setOpen(null); await reload(); toast('Put away.'); } catch (e) { toast(friendlyError(e)); } }}>
            <Archive size={14} aria-hidden /> Put away
          </button>
        )}
      </article>
    );
  }

  return (
    <div className="da-wrap">
      {data.open.length > 0 && (
        <section className="crm-card">
          <h3 className="da-h"><Lightbulb size={16} aria-hidden /> Open opportunities</h3>
          <div className="crm-table-wrap">
            <table className="crm-table">
              <thead><tr><th>Opportunity</th><th>Kind</th><th>Priority</th><th>Where it stands</th><th>From</th></tr></thead>
              <tbody>
                {data.open.map((o) => (
                  <tr key={`${o.reportId}-${o.id}`}>
                    <td><span className="crm-cell-main">{o.title}</span>{o.owner && <span className="crm-sub" style={{ display: 'block' }}>{o.owner}</span>}</td>
                    <td>{KIND[o.kind] ?? o.kind}</td>
                    <td><Pill tone={PRIORITY[o.priority] ?? 'neutral'}>{o.priority}</Pill></td>
                    <td>{editable ? (
                      <select className="crm-select da-status" value={o.status} aria-label="Where it stands" onChange={(e) => void move(o.reportId, o.id, e.target.value)}>
                        {data.statuses.map((s) => <option key={s} value={s}>{STATUS[s]?.l ?? s}</option>)}
                      </select>
                    ) : <Pill tone={STATUS[o.status]?.tone ?? 'neutral'}>{STATUS[o.status]?.l ?? o.status}</Pill>}</td>
                    <td><button type="button" className="crm-btn is-ghost is-sm" onClick={() => setOpen(o.reportId)}>{o.report}</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      )}

      {data.items.length === 0 ? (
        <Empty title="No analysis yet">Ask Claude to analyse the disease data. Each analysis lands here with its key figures, what it found and the opportunities it points to.</Empty>
      ) : (
        <div className="da-list">
          {data.items.map((x) => (
            <button key={x.id} type="button" className="crm-card da-card" onClick={() => setOpen(x.id)}>
              <span className="crm-sub">{x.scope}{x.from ? ` · ${day(x.from)}${x.to && x.to !== x.from ? ` to ${day(x.to)}` : ''}` : ''}</span>
              <strong>{x.title}</strong>
              <span className="da-card-sum">{x.summary}</span>
              <span className="crm-sub">{x.opportunities.length} opportunities · {x.opportunities.filter((o) => o.status === 'done').length} done{x.status === 'draft' ? ' · draft' : ''}</span>
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
