'use client';

import { useState } from 'react';
import Link from 'next/link';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Pill, Skeleton, useLoader, type Tone } from '@/components/crm/ui';

interface Row {
  id: string; kind: string; title: string; language: string; previewText: string; recipientCount: number; scheduledAt?: string | null; status: string; error?: string | null;
  sentAt?: string | null; createdAt: string; sentCount: number; deliveredCount: number; readCount: number; replyCount: number; failedCount: number;
  audience: string; createdBy: string; leads: number; booked: number;
}
interface Res { upcoming: Row[]; recent: Row[]; days: number }

const ST: Record<string, { l: string; tone: Tone }> = {
  scheduled: { l: 'Scheduled', tone: 'info' }, sending: { l: 'Sending', tone: 'warn' }, sent: { l: 'Sent', tone: 'ok' },
  failed: { l: 'Failed', tone: 'bad' }, cancelled: { l: 'Cancelled', tone: 'neutral' },
};
const when = (d?: string | null) => (d ? new Date(d).toLocaleString('en-IN', { weekday: 'short', day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' }) : 'Now');
const pct = (a: number, b: number) => (b ? `${Math.round((a * 100) / b)}%` : '–');

/** WhatsApp broadcasts that are waiting to go, beside the week's posts, and how the recent ones did. Made in WhatsApp → Broadcasts. */
export function BrandBroadcasts() {
  const [days, setDays] = useState(30);
  const { data, error, loading, reload } = useLoader(() => crm.get<Res>(`/api/v1/brand/broadcasts?days=${days}`), [days]);
  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={420} />;
  if (!data) return null;
  return (
    <div className="bs-stack">
      <section className="crm-card">
        <div className="crm-card-head">
          <h2 className="crm-h" style={{ margin: 0 }}>Waiting to go</h2>
          <span style={{ flex: 1 }} />
          <Link className="crm-btn is-secondary is-sm" href="/admin/whatsapp?tab=broadcasts">Open WhatsApp broadcasts</Link>
        </div>
        {data.upcoming.length === 0 ? <Empty title="Nothing scheduled">Broadcasts scheduled in WhatsApp show up here.</Empty> : (
          <div className="bs-week-list">
            {data.upcoming.map((b) => (
              <div key={b.id} className="bs-week-item is-static">
                <span className="bs-week-day">{when(b.scheduledAt)}</span>
                <span className="bs-week-main"><strong>{b.title}</strong><span className="crm-sub">{b.audience} · {b.recipientCount.toLocaleString('en-IN')} people · by {b.createdBy}</span><span className="bs-bc-text">{b.previewText}</span></span>
                <span className="bs-week-side"><Pill tone={(ST[b.status] ?? ST.scheduled).tone}>{(ST[b.status] ?? ST.scheduled).l}</Pill></span>
              </div>
            ))}
          </div>
        )}
      </section>
      <section className="crm-card">
        <div className="crm-card-head">
          <h2 className="crm-h" style={{ margin: 0 }}>Sent</h2>
          <span style={{ flex: 1 }} />
          <select className="crm-select bs-topic" value={days} onChange={(e) => setDays(Number(e.target.value))}>
            {[7, 30, 90].map((d) => <option key={d} value={d}>Last {d} days</option>)}
          </select>
        </div>
        {data.recent.length === 0 ? <Empty title="None sent">Nothing went out in this period.</Empty> : (
          <div className="crm-table-wrap">
            <table className="crm-table">
              <thead><tr><th>Broadcast</th><th>When</th><th className="is-num">Sent</th><th className="is-num">Read</th><th className="is-num">Replies</th><th className="is-num">Leads · came</th><th>Status</th></tr></thead>
              <tbody>
                {data.recent.map((b) => (
                  <tr key={b.id}>
                    <td><span className="crm-cell-main">{b.title}</span><span className="crm-cell-sub crm-sub">{b.audience}</span></td>
                    <td>{when(b.sentAt ?? b.scheduledAt ?? b.createdAt)}</td>
                    <td className="is-num">{b.sentCount.toLocaleString('en-IN')}</td>
                    <td className="is-num">{pct(b.readCount, b.sentCount)}</td>
                    <td className="is-num">{b.replyCount}</td>
                    <td className="is-num">{b.leads} · {b.booked}</td>
                    <td><Pill tone={(ST[b.status] ?? ST.sent).tone}>{(ST[b.status] ?? ST.sent).l}</Pill></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </div>
  );
}
