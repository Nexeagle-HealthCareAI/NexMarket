'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Skeleton, useLoader } from '@/components/crm/ui';

import { t as tx, useLang } from '@/lib/i18n';
export interface PeriodPick { key: string; from?: string; to?: string }

export const PERIODS: { key: string; label: string }[] = [
  { key: 'today', label: 'Today' }, { key: 'yesterday', label: 'Yesterday' }, { key: 'week', label: 'This week' },
  { key: 'month', label: 'This month' }, { key: '30', label: 'Last 30 days' }, { key: 'custom', label: 'Pick dates' },
];

/** The query string a period adds: period=…, and from/to for picked dates. */
export function periodQuery(p: PeriodPick): string {
  const sp = new URLSearchParams({ period: p.key });
  if (p.key === 'custom' && p.from && p.to) { sp.set('from', p.from); sp.set('to', p.to); }
  return sp.toString();
}

/** Today, Yesterday, This week, This month, Last 30 days, or two dates. */
export function PeriodBar({ value, onChange, label = 'Period' }: { value: PeriodPick; onChange: (p: PeriodPick) => void; label?: string }) {
  useLang();
  const [today] = useState(() => new Date(Date.now() + 5.5 * 3600 * 1000).toISOString().slice(0, 10));
  return (
    <div className="crm-chips lp-periods" role="group" aria-label={label}>
      {PERIODS.map((p) => (
        <button key={p.key} type="button" className="crm-chip" aria-pressed={value.key === p.key}
          onClick={() => onChange(p.key === 'custom' ? { key: 'custom', from: value.from ?? today, to: value.to ?? today } : { key: p.key })}>
          {tx(p.label)}
        </button>
      ))}
      {value.key === 'custom' && (
        <span className="lp-dates">
          <label className="crm-sr" htmlFor="lp-from">{tx("From")}</label>
          <input id="lp-from" type="date" className="crm-input" max={value.to ?? today} value={value.from ?? ''} onChange={(e) => onChange({ ...value, from: e.target.value })} />
          <span aria-hidden>to</span>
          <label className="crm-sr" htmlFor="lp-to">{tx("To")}</label>
          <input id="lp-to" type="date" className="crm-input" min={value.from} max={today} value={value.to ?? ''} onChange={(e) => onChange({ ...value, to: e.target.value })} />
        </span>
      )}
    </div>
  );
}

interface Member { agentId: string; name: string; leadsGiven: number; replies: number; peopleReplied: number; calls: number; notes: number; moves: number; booked: number; came: number; openNow: number; lateNow: number }
interface Day { day: string; leads: number; replied: number; booked: number; came: number; replies: number; inbound: number }
interface Progress {
  period: { key: string; label: string; from: string; to: string }; targetMinutes: number;
  leads: number; replied: number; repliedInTime: number; medianReplyMinutes: number | null;
  status: Record<string, number>; moves: Record<string, number>; reopened: number;
  messages: { inbound: number; people: number; team: number; automatic: number };
  calls: number; notes: number;
  now: { open: number; unassigned: number; late: number; appointments: number };
  bySource: { source: string; label: string; n: number; replied: number; booked: number; came: number }[];
  team: Member[]; days: Day[];
}

const pct = (a: number, b: number) => (b ? `${Math.round((a / b) * 100)}%` : '–');
const mins = (n: number | null) => (n == null ? '–' : n < 60 ? `${n} min` : n < 1440 ? `${Math.round(n / 60)} h` : `${Math.round(n / 1440)} d`);
const dayName = (d: string) => new Date(`${d}T00:00:00`).toLocaleDateString('en-IN', { weekday: 'short', day: 'numeric', month: 'short' });

function Stat({ label, value, sub, tone }: { label: string; value: string | number; sub?: string; tone?: 'ok' | 'bad' }) {
  useLang();
  return (
    <div className={`lp-stat${tone ? ` is-${tone}` : ''}`}>
      <span className="lp-stat-label">{label}</span>
      <strong className="lp-stat-value">{value}</strong>
      {sub && <span className="crm-sub">{sub}</span>}
    </div>
  );
}

/**
 * How the leads work is going in the chosen period: leads in and how far they got, reply speed, what each person did,
 * where leads came from, and day by day. Numbers only; open a lead from the list to see its conversation.
 */
export function LeadProgress({ period }: { period: PeriodPick }) {
  useLang();
  const q = periodQuery(period);
  const { data, error, loading, reload } = useLoader(() => crm.get<Progress>(`/api/v1/leads/progress?${q}`), [q]);
  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={320} />;
  if (!data) return null;
  const d = data;
  const late = d.medianReplyMinutes != null && d.medianReplyMinutes > d.targetMinutes;
  const maxDay = Math.max(1, ...d.days.map((x) => x.leads));

  return (
    <section className="crm-card lp-wrap" aria-label={tx("Progress: {a}", { a: d.period.label })}>
      <div className="lp-head">
        <h2 className="crm-h" style={{ margin: 0 }}>How it&apos;s going: {d.period.label}</h2>
        <span className="crm-sub">{d.period.from === d.period.to ? dayName(d.period.from) : `${dayName(d.period.from)} to ${dayName(d.period.to)}`}</span>
      </div>

      <div className="lp-stats">
        <Stat label={tx("Leads came in")} value={d.leads} sub={tx("{a} people wrote on WhatsApp", { a: d.messages.people })} />
        <Stat label={tx("Replied")} value={pct(d.replied, d.leads)} sub={tx("{a} within {b} min", { a: d.repliedInTime, b: d.targetMinutes })} />
        <Stat label={tx("Typical first reply")} value={mins(d.medianReplyMinutes)} sub={tx("Target: {a} min", { a: d.targetMinutes })} tone={late ? 'bad' : undefined} />
        <Stat label={tx("Booked")} value={d.moves.appointment ?? 0} sub={tx("Moved to appointment")} />
        <Stat label={tx("Came to the hospital")} value={(d.moves.arrived ?? 0) + (d.moves.admitted ?? 0)} sub={`${d.moves.admitted ?? 0} admitted`} tone="ok" />
        <Stat label={tx("Replies sent")} value={d.messages.team} sub={`${d.messages.automatic} automatic`} />
        <Stat label={tx("Calls and notes")} value={d.calls + d.notes} sub={tx("{a} calls, {b} notes", { a: d.calls, b: d.notes })} />
        <Stat label={tx("Not interested")} value={d.moves.lost ?? 0} sub={d.reopened ? tx("{a} came back", { a: d.reopened }) : undefined} />
      </div>

      <div className="lp-now">
        <strong>Right now:</strong>
        <span>{d.now.open}{tx(" open leads")}</span>
        <span className={d.now.late ? 'is-bad' : undefined}>{tx("{a} waiting over {b} min", { a: d.now.late, b: d.targetMinutes })}</span>
        <span className={d.now.unassigned ? 'is-warn' : undefined}>{d.now.unassigned}{tx(" with nobody")}</span>
        <span>{d.now.appointments}{tx(" with an appointment")}</span>
      </div>

      <div className="lp-grid">
        <div>
          <h3 className="lp-h">{tx("Team")}</h3>
          {d.team.length === 0 ? <p className="crm-sub">{tx("Nobody worked on leads in this period.")}</p> : (
            <div className="crm-table-wrap">
              <table className="crm-table lp-table">
                <thead><tr><th>{tx("Person")}</th><th className="is-num">{tx("Replies")}</th><th className="is-num">{tx("Calls")}</th><th className="is-num">{tx("Notes")}</th><th className="is-num">{tx("Moves")}</th><th className="is-num">{tx("Booked")}</th><th className="is-num">{tx("Came")}</th><th className="is-num">{tx("Open now")}</th><th className="is-num">{tx("Late now")}</th></tr></thead>
                <tbody>
                  {d.team.map((m) => (
                    <tr key={m.agentId}>
                      <td>{m.name}{m.leadsGiven ? <span className="crm-sub" style={{ display: 'block' }}>{m.leadsGiven}{tx(" new leads given")}</span> : null}</td>
                      <td className="is-num" title={`${m.peopleReplied} people`}>{m.replies}</td>
                      <td className="is-num">{m.calls}</td><td className="is-num">{m.notes}</td><td className="is-num">{m.moves}</td>
                      <td className="is-num">{m.booked}</td><td className="is-num">{m.came}</td><td className="is-num">{m.openNow}</td>
                      <td className={`is-num${m.lateNow ? ' lp-bad' : ''}`}>{m.lateNow}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
        <div>
          <h3 className="lp-h">{tx("Where they came from")}</h3>
          {d.bySource.length === 0 ? <p className="crm-sub">{tx("No leads in this period.")}</p> : (
            <div className="crm-table-wrap">
              <table className="crm-table lp-table">
                <thead><tr><th>{tx("Source")}</th><th className="is-num">{tx("Leads")}</th><th className="is-num">{tx("Replied")}</th><th className="is-num">{tx("Booked")}</th><th className="is-num">{tx("Came")}</th></tr></thead>
                <tbody>{d.bySource.map((s) => <tr key={s.source}><td>{tx(s.label)}</td><td className="is-num">{s.n}</td><td className="is-num">{s.replied}</td><td className="is-num">{s.booked}</td><td className="is-num">{s.came}</td></tr>)}</tbody>
              </table>
            </div>
          )}
          <h3 className="lp-h" style={{ marginTop: 16 }}>{tx("Where this period's leads are now")}</h3>
          <div className="lp-funnel">
            {(['new', 'contacted', 'appointment', 'arrived', 'admitted', 'lost'] as const).map((k) => (
              <span key={k}><strong>{d.status[k] ?? 0}</strong> {k === 'lost' ? tx("not interested") : k}</span>
            ))}
          </div>
        </div>
      </div>

      {d.days.length > 1 && (
        <div>
          <h3 className="lp-h">{tx("Day by day")}</h3>
          <div className="crm-table-wrap">
            <table className="crm-table lp-table">
              <thead><tr><th>{tx("Day")}</th><th>{tx("Leads")}</th><th className="is-num">{tx("Replied")}</th><th className="is-num">{tx("Messages in")}</th><th className="is-num">{tx("Replies sent")}</th><th className="is-num">{tx("Booked")}</th><th className="is-num">{tx("Came")}</th></tr></thead>
              <tbody>
                {[...d.days].reverse().map((x) => (
                  <tr key={x.day}>
                    <td>{dayName(x.day)}</td>
                    <td><span className="lp-bar-cell"><span className="lp-bar" style={{ width: `${(x.leads / maxDay) * 100}%` }} aria-hidden /><span>{x.leads}</span></span></td>
                    <td className="is-num">{x.replied}</td><td className="is-num">{x.inbound}</td><td className="is-num">{x.replies}</td>
                    <td className="is-num">{x.booked}</td><td className="is-num">{x.came}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </section>
  );
}
