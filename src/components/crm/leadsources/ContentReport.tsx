'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, rupees, Skeleton, useLoader } from '@/components/crm/ui';

interface ContentRow {
  id: string; code?: string | null; name: string; kind: string; channel: string; topic?: string | null; publishedOn?: string | null; broadcast: boolean; isActive?: boolean;
  leads: number; firstTouch: number; came: number; admitted: number; cost?: number | null; perLead?: number | null; perPatient?: number | null;
  /** The Instagram or Facebook post it went out as, with its numbers from Meta (fetched every morning). */
  post?: { channel: string; views?: number | null; reach?: number | null; saves?: number | null; shares?: number | null; likes?: number | null; comments?: number | null; permalink?: string | null; at?: string | null; perThousand?: number | null } | null;
  tied?: boolean;
}
interface HeardRes { asked: number; notAsked: number; answers: { key: string; label: string; leads: number; came: number }[] }
interface ContentRes {
  days: number; rows: ContentRow[]; heard?: HeardRes;
  blind: { leads: number; unknown: number; byWay: { way: string; leads: number; unknown: number }[] };
}

const KIND_SHORT: Record<string, string> = { reel: 'Reel', post: 'Post', story: 'Story', video: 'Video', ad: 'Ad', template: 'Template', page: 'Page', poster: 'Poster', place: 'Place', broadcast: 'Broadcast' };
const SORTS = [{ key: 'came', label: 'Patients' }, { key: 'leads', label: 'Leads' }, { key: 'views', label: 'Views' }, { key: 'perPatient', label: 'Cost per patient' }] as const;
const SOCIAL = new Set(['reel', 'post', 'story', 'video']);
const n = (v?: number | null) => (v == null ? '–' : v >= 100000 ? `${(v / 100000).toFixed(1)}L` : v >= 1000 ? `${(v / 1000).toFixed(1)}k` : String(v));

/**
 * What each piece of content brought: leads (any touch and as the first one), patients who came, admissions and cost.
 * Under it, the blind spot: the share of leads that came with nothing to say where from, by how they reached the hospital.
 */
export function ContentReport({ days }: { days: number }) {
  const data = useLoader(() => crm.get<ContentRes>(`/api/v1/lead-sources/content?days=${days}`), [days]);
  const [sort, setSort] = useState<typeof SORTS[number]['key']>('came');
  const d = data.data;
  // Reels and posts tied to their post show even with no leads yet: their views say whether anyone saw them.
  const rows = d ? [...d.rows].filter((r) => r.leads > 0 || r.post != null || (r.isActive && SOCIAL.has(r.kind))).sort((a, b) => sort === 'perPatient'
    ? (a.perPatient ?? Number.MAX_SAFE_INTEGER) - (b.perPatient ?? Number.MAX_SAFE_INTEGER)
    : sort === 'views' ? ((b.post?.views ?? b.post?.reach ?? -1) - (a.post?.views ?? a.post?.reach ?? -1)) || (b.leads - a.leads)
    : (b[sort] - a[sort]) || (b.leads - a.leads)) : [];
  const heardMax = Math.max(1, ...(d?.heard?.answers ?? []).map((a) => a.leads));
  const blindPct = d && d.blind.leads > 0 ? Math.round((100 * d.blind.unknown) / d.blind.leads) : 0;

  return (
    <>
      <section className="crm-card is-flush" aria-labelledby="ls-content-h">
        <div className="crm-card-head">
          <div>
            <h2 id="ls-content-h" className="crm-h2">What each piece of content brought</h2>
            <p className="crm-sub" style={{ margin: '4px 0 0' }}>Leads that came through a reel, post, ad, broadcast, page or place, and how many became patients. “First” counts leads it brought in for the first time. Views come from Instagram and Facebook every morning, for reels and posts whose caption carries their code.</p>
          </div>
          <div className="crm-chips" role="group" aria-label="Sort by">
            {SORTS.map((s) => <button key={s.key} type="button" className="crm-chip" aria-pressed={sort === s.key} onClick={() => setSort(s.key)}>{s.label}</button>)}
          </div>
        </div>
        {data.error && <div style={{ padding: '0 22px 16px' }}><ErrorBox message={data.error} onRetry={data.reload} /></div>}
        {!d ? <div style={{ padding: '0 22px 16px' }}><Skeleton h={160} /></div> : rows.length === 0 ? (
          <Empty title="No content in this period yet"><span className="crm-sub">Add reels, posts and ads above before they go out, and use their links and caption line.</span></Empty>
        ) : (
          <div className="crm-table-wrap">
            <table className="crm-table" style={{ minWidth: 960 }}>
              <thead><tr><th>Content</th><th className="num">Views</th><th className="num" title="Leads for every 1,000 views (or people reached)">Leads per 1,000 views</th><th className="num">Leads</th><th className="num">First</th><th className="num">Came</th><th className="num">Admitted</th><th className="num">Cost per patient</th></tr></thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={`${r.broadcast ? 'b' : 'c'}-${r.id}`}>
                    <td>
                      <div className="crm-cell-main">{r.name}</div>
                      <div className="crm-cell-sub"><span className={`ls-kind is-${r.kind}`}>{KIND_SHORT[r.kind] ?? r.kind}</span>{r.code ? <> <code className="ls-code">{r.code}</code></> : null}{r.topic ? ` · ${r.topic}` : ''}{r.publishedOn ? ` · ${new Date(r.publishedOn).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' })}` : ''}</div>
                      {r.post ? (
                        <div className="crm-cell-sub">
                          {r.post.reach != null && <>{n(r.post.reach)} reached · </>}{r.post.saves != null && <>{n(r.post.saves)} saves · </>}{r.post.shares != null && <>{n(r.post.shares)} shares · </>}
                          {r.post.permalink ? <a href={r.post.permalink} target="_blank" rel="noopener noreferrer">Open on {r.post.channel === 'instagram' ? 'Instagram' : 'Facebook'}</a> : (r.post.channel === 'instagram' ? 'Instagram' : 'Facebook')}
                        </div>
                      ) : SOCIAL.has(r.kind) && !r.broadcast && (r.channel === 'instagram' || r.channel === 'facebook') ? <div className="crm-cell-sub">{r.tied ? 'That post isn’t among the fetched posts: check its link' : 'Not matched to a post yet: put the code in its caption, or paste the post’s link on it'}</div> : null}
                    </td>
                    <td className="num">{n(r.post?.views ?? r.post?.reach)}</td>
                    <td className="num">{r.post?.perThousand != null ? r.post.perThousand : '–'}</td>
                    <td className="num">{r.leads}</td>
                    <td className="num">{r.firstTouch}</td>
                    <td className="num"><strong>{r.came}</strong></td>
                    <td className="num">{r.admitted}</td>
                    <td className="num">{r.perPatient != null ? rupees(r.perPatient) : r.cost ? '–' : <span className="crm-sub">add cost</span>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {d?.heard && (d.heard.asked > 0 || d.heard.notAsked > 0) && (
        <section className="crm-card is-flush" aria-labelledby="ls-heard-h">
          <div className="crm-card-head">
            <div>
              <h2 id="ls-heard-h" className="crm-h2">What callers and walk-ins told the desk</h2>
              <p className="crm-sub" style={{ margin: '4px 0 0' }}>
                Answers to “How did you hear about us?”. {d.heard.asked} asked{d.heard.notAsked > 0 ? `, ${d.heard.notAsked} phoned or walked in and weren’t asked yet` : ''}. Ask from the lead in the leads inbox.
              </p>
            </div>
          </div>
          {d.heard.answers.length === 0 ? <p className="crm-sub" style={{ padding: '0 22px 16px', margin: 0 }}>Nobody has been asked in these dates yet.</p> : (
            <div className="ls-blind">
              {d.heard.answers.map((a) => (
                <div key={a.key} className="ls-blind-row">
                  <span>{a.label}</span>
                  <span className="ls-blind-bar is-heard" role="img" aria-label={`${a.leads} people`}><span style={{ width: `${Math.round((100 * a.leads) / heardMax)}%` }} /></span>
                  <strong>{a.leads} {a.leads === 1 ? 'person' : 'people'} · {a.came} came</strong>
                </div>
              ))}
            </div>
          )}
        </section>
      )}

      {d && d.blind.leads > 0 && (
        <section className="crm-card is-flush" aria-labelledby="ls-blind-h">
          <div className="crm-card-head">
            <div>
              <h2 id="ls-blind-h" className="crm-h2">Leads with no known source: {blindPct}%</h2>
              <p className="crm-sub" style={{ margin: '4px 0 0' }}>{d.blind.unknown} of {d.blind.leads} leads came with no code, ad, broadcast, page or partner. Shrink it with caption lines, ig.me links and asking callers how they heard.</p>
            </div>
          </div>
          <div className="ls-blind">
            {d.blind.byWay.map((w) => (
              <div key={w.way} className="ls-blind-row">
                <span>{w.way}</span>
                <span className="ls-blind-bar" role="img" aria-label={`${w.unknown} of ${w.leads} unknown`}><span style={{ width: `${w.leads ? Math.round((100 * w.unknown) / w.leads) : 0}%` }} /></span>
                <strong>{w.unknown} of {w.leads} unknown</strong>
              </div>
            ))}
          </div>
        </section>
      )}
    </>
  );
}
