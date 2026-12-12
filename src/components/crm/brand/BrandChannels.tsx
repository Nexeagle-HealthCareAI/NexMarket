'use client';

import { useState } from 'react';
import Link from 'next/link';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Pill, Skeleton, useLoader } from '@/components/crm/ui';

interface Row { channel: string; posts: number; leads: number; booked: number }
interface Conn { key: string; label: string; direct: boolean; connected: boolean; account?: string | null; expiresAt?: string | null; expiresSoon?: boolean; note?: string | null }
interface ChannelsRes { days: number; results: Row[]; connections: Conn[]; linkedinPostAs: string; isAdmin: boolean }

const NAME: Record<string, string> = {
  website: 'His website pages', linkedin: 'LinkedIn', facebook: 'Facebook', instagram: 'Instagram', gbp: 'Google Business Profile',
  quora: 'Quora', reddit: 'Reddit', substack: 'Substack', x: 'X', threads: 'Threads', telegram: 'Telegram', sharechat: 'ShareChat',
};

/** Which of his channels are connected, and what approved answers brought in on each. */
export function BrandChannels() {
  const [days, setDays] = useState(30);
  const { data, error, loading, reload } = useLoader(() => crm.get<ChannelsRes>(`/api/v1/brand/channels?days=${days}`), [days]);
  if (error && !data) return <ErrorBox message={error} onRetry={reload} />;
  if (loading && !data) return <Skeleton h={520} />;
  if (!data) return null;
  return (
    <div className="bs-stack">
      <section className="crm-card">
        <div className="crm-card-head">
          <h2 className="crm-h" style={{ margin: 0 }}>Connections</h2>
          <span className="crm-sub">Connected in Facebook &amp; Instagram → Setup</span>
          <span style={{ flex: 1 }} />
          {data.isAdmin && <Link className="crm-btn is-secondary is-sm" href="/admin/social?tab=setup">Open Setup</Link>}
        </div>
        <div className="bs-conns">
          {data.connections.map((c) => (
            <div key={c.key} className="bs-conn">
              <div className="bs-conn-head">
                <strong>{c.label}</strong>
                <span style={{ flex: 1 }} />
                {!c.direct ? <Pill tone="warn">By hand</Pill> : c.connected ? <Pill tone="ok" dot>Connected</Pill> : <Pill tone="neutral">Not connected</Pill>}
              </div>
              <span className="crm-sub">
                {c.key === 'linkedin' && c.connected ? `Posts as ${data.linkedinPostAs === 'person' ? 'his own profile' : 'the page'}${c.account ? ` (${c.account})` : ''}. `
                  : c.account ? `${c.account}. ` : ''}
                {!c.direct ? 'No posting API: prepared in Social → Publish for a person to post.' : !c.connected ? 'Until it is connected, posts wait to be posted by hand.' : ''}
                {c.key === 'linkedin' && c.expiresSoon && ' The LinkedIn sign-in ends within a week: sign in again in Setup.'}
              </span>
            </div>
          ))}
          <div className="bs-conn">
            <div className="bs-conn-head"><strong>YouTube Shorts</strong><span style={{ flex: 1 }} /><Pill tone="neutral">He records</Pill></div>
            <span className="crm-sub">The script is written with each answer; he records it and it is uploaded to his channel.</span>
          </div>
        </div>
      </section>

      <section className="crm-card">
        <div className="crm-card-head">
          <h2 className="crm-h" style={{ margin: 0 }}>What each channel brings</h2>
          <span style={{ flex: 1 }} />
          <div className="crm-chips" role="group" aria-label="Period">
            {[30, 90, 365].map((d) => <button key={d} type="button" className="crm-chip" aria-pressed={days === d} onClick={() => setDays(d)}>Last {d === 365 ? 'year' : `${d} days`}</button>)}
          </div>
        </div>
        {data.results.every((r) => r.posts === 0 && r.leads === 0) ? (
          <p className="crm-sub">Nothing yet. Once approved answers are published and posted, their leads and patients show here.</p>
        ) : (
          <div className="crm-table-wrap">
            <table className="crm-table">
              <thead><tr><th scope="col">Channel</th><th scope="col" className="is-num">Posted</th><th scope="col" className="is-num">Leads</th><th scope="col" className="is-num">Came in</th></tr></thead>
              <tbody>
                {data.results.map((r) => (
                  <tr key={r.channel}><td><strong>{NAME[r.channel] ?? r.channel}</strong></td><td className="is-num">{r.posts}</td><td className="is-num">{r.leads}</td><td className="is-num"><strong>{r.booked}</strong></td></tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <p className="crm-sub" style={{ marginBottom: 0 }}>A lead counts when someone reaches the hospital through a post&apos;s tracked link or code, or enquires from his answer&apos;s page. “Came in” counts those leads marked arrived or admitted.</p>
      </section>
    </div>
  );
}
