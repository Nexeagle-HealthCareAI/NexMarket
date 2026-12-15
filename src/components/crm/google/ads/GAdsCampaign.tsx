'use client';

import { useCallback, useEffect, useState } from 'react';
import { ArrowLeft, Ban, ExternalLink, Plus } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Pill, Skeleton, friendlyError, stageLabel } from '@/components/crm/ui';
import { costTone, n0 } from '@/components/crm/social/SocialAds';
import { moneyFmt } from '@/components/crm/social/shared';
import { GBudgetCell } from './GoogleAds';
import { REASON_TEXT, STATUS_TEXT, gDay, putGBudget, type GMeta, type GRow } from './types';

interface Detail {
  campaign: GRow; currency: string;
  days: { date: string; spend: number; clicks: number; calls: number; leads: number; came: number }[];
  keywords: { id: string; adGroup?: string | null; text: string; match?: string | null; status?: string | null; clicks: number; spend: number; leads: number; came: number }[];
  searches: { text: string; clicks: number; spend: number; isKeyword: boolean; blocked: boolean }[];
  blocked: string[];
  leads: { id: string; name?: string | null; at: string; channel: string; keyword?: string | null; status?: string | null; toldGoogle?: string | null; googleError?: string | null }[];
  changes: { kind: string; text: string; by: string; byName?: string | null; at: string }[];
  page?: string | null; approvedBy?: string | null; approvedAt?: string | null; adsUrl: string;
}

const shortDay = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'UTC' });
const dayIst = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'Asia/Kolkata' });
const HOW: Record<string, { label: string; cls: string }> = {
  whatsapp: { label: 'WhatsApp', cls: 'is-wa' }, web: { label: 'Website form', cls: 'is-web' }, form: { label: 'Lead form', cls: 'is-form' },
};
const TOLD: Record<string, string> = { admitted: 'Came and admitted, sent', arrived: 'Came, sent', error: 'Google refused it', noclick: 'No ad click to report' };

/** One Google Ads campaign: switch and budget, 14 days of spend against patients, keywords, what people typed, its leads and history. */
export function GAdsCampaign({ id, meta, toast, onBack }: { id: string; meta: GMeta; toast: (m: string) => void; onBack: () => void }) {
  const [d, setD] = useState<Detail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const load = useCallback(async () => {
    try { setD(await crm.get<Detail>(`/api/v1/google/ads/campaigns/${id}?days=14`)); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [id]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  if (error && !d) return <div className="mad-page"><button type="button" className="wa-link" onClick={onBack}><ArrowLeft size={15} aria-hidden /> Google Ads</button><ErrorBox message={error} onRetry={load} /></div>;
  if (!d) return <Skeleton h={600} />;
  const c = d.campaign;
  const money = moneyFmt(d.currency, 0);
  const editor = meta.canEdit && c.state !== 'ended';
  const maxSpend = Math.max(1, ...d.days.map((x) => x.spend));

  const toggle = async () => {
    const on = c.status !== 'ENABLED';
    if (on && !window.confirm(`Switch "${c.name}" on? It starts spending${c.dailyBudget ? ` up to ${money.format(c.dailyBudget)} a day` : ''}.`)) return;
    setBusy('status');
    try { await crm.post(`/api/v1/google/ads/campaigns/${id}/status`, { on }); toast(on ? 'Switched on in Google Ads.' : 'Paused in Google Ads.'); await load(); } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };
  const saveBudget = async (v: number) => {
    try { if (!(await putGBudget(id, v))) return false; toast('Budget changed in Google Ads.'); await load(); return true; } catch (e) { toast(friendlyError(e)); return false; }
  };
  const term = async (text: string, kind: 'block' | 'keyword') => {
    if (kind === 'block' && !window.confirm(`Stop "${c.name}" showing for searches with "${text}"?`)) return;
    setBusy(kind + text);
    try {
      await crm.post(`/api/v1/google/ads/campaigns/${id}/${kind}`, { text });
      toast(kind === 'block' ? `Blocked "${text}".` : `Added "${text}" as a keyword.`);
      await load();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };

  const status = c.state === 'ended' ? 'Ended' : STATUS_TEXT[c.primary ?? ''] ?? (c.status === 'ENABLED' ? 'Running' : 'Paused');
  const tone = c.state === 'ended' ? 'neutral' : c.primary === 'NOT_ELIGIBLE' ? 'bad' : c.primary === 'PENDING' || c.primary === 'LIMITED' ? 'warn' : c.status === 'ENABLED' ? 'ok' : 'neutral';

  return (
    <div className="mad-page">
      <div className="mad-head">
        <button type="button" className="wa-link" onClick={onBack}><ArrowLeft size={15} aria-hidden /> Google Ads</button>
        <h2 className="crm-h1" style={{ margin: 0, fontSize: 24 }}>{c.name}</h2>
        <Pill tone={tone} dot>{status}</Pill>
        <span className="gads-type">{c.channel === 'SEARCH' ? 'Search' : c.channel}</span>
        <span style={{ flex: 1 }} />
        <a className="wa-link so-ext" href={d.adsUrl} target="_blank" rel="noopener noreferrer">Open in Google Ads <ExternalLink size={13} aria-hidden /></a>
        {editor && <button type="button" className={`crm-btn${c.status === 'ENABLED' ? ' is-secondary' : ''}`} disabled={busy === 'status'} onClick={() => void toggle()}>{c.status === 'ENABLED' ? 'Pause' : 'Switch on'}</button>}
      </div>
      <span className="crm-sub">
        {c.reasons.length > 0 && c.primary !== 'ELIGIBLE' ? `Google: ${c.reasons.map((r) => REASON_TEXT[r] ?? r.toLowerCase().replace(/_/g, ' ')).join(', ')}. ` : ''}
        {c.start ? `From ${gDay(c.start)}` : ''}{c.end ? ` to ${gDay(c.end)}` : ''}{d.page ? ` · opens ${d.page}` : ''}
        {d.approvedBy ? ` · approved by ${d.approvedBy}${d.approvedAt ? ` on ${dayIst.format(new Date(d.approvedAt))}` : ''}` : ''}
      </span>

      <div className="crm-kpis">
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Spent · 14 days</span><span className="crm-kpi-value">{money.format(c.spend)}</span><span className="crm-sub">{n0.format(c.clicks)} clicks{c.clicks > 0 ? ` · ${money.format(c.spend / c.clicks)} a click` : ''}</span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Calls from ads</span><span className="crm-kpi-value">{n0.format(c.calls)}</span><span className="crm-sub">Google counts calls; it doesn&apos;t share the number</span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Leads in the CRM</span><span className="crm-kpi-value">{n0.format(c.leads)}</span><span className="crm-sub">{c.byWhatsApp} WhatsApp · {c.byForm} form · {c.byLeadForm} lead form</span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Came · admitted</span><span className="crm-kpi-value">{c.came} · {c.admitted}</span><span className="crm-sub">Told to Google when they come</span></div>
        <div className="crm-card crm-kpi"><span className="crm-kpi-label">Cost per patient</span><span className="crm-kpi-value" style={{ color: costTone(c.costPerPatient) }}>{c.costPerPatient != null ? money.format(c.costPerPatient) : '—'}</span><span className="crm-sub">{c.costPerLead != null ? `${money.format(c.costPerLead)} per lead` : 'Spend ÷ patients who came'}</span></div>
      </div>

      <div className="mad-split">
        <div className="mad-main">
          <section className="crm-card mad-sec">
            <div className="so-bar">
              <h2 className="crm-h2" style={{ margin: 0, flex: 1 }}>Last 14 days</h2>
              <span className="crm-sub"><span className="mad-key is-bar gads-bar" aria-hidden /> Spent <span className="mad-key is-dot" aria-hidden /> Patients who came, by the day they first got in touch</span>
            </div>
            <div className="mad-chart" role="img" aria-label={`Spend per day over 14 days, ${money.format(c.spend)} in all; ${c.came} patients came`}>
              {d.days.map((x) => (
                <div key={x.date} className="mad-bar-col" title={`${shortDay.format(new Date(x.date + 'T00:00:00Z'))}: ${money.format(x.spend)} · ${x.clicks} clicks · ${x.leads} leads · ${x.came} came`}>
                  <span className={x.came ? 'mad-dot' : 'mad-dot is-empty'}>{x.came || ''}</span>
                  <div className="mad-bar gads-bar" style={{ height: `${Math.round((x.spend / maxSpend) * 130)}px` }} />
                  <span className="mad-bar-day">{shortDay.format(new Date(x.date + 'T00:00:00Z')).split(' ')[0]}</span>
                </div>
              ))}
            </div>
          </section>

          <div className="gads-two">
            <section className="crm-card mad-sec">
              <h2 className="crm-h2">Keywords</h2>
              {d.keywords.length === 0 ? <span className="crm-sub">No keywords.</span> : (
                <div className="crm-table-wrap">
                  <table className="crm-table">
                    <thead><tr><th scope="col">Keyword</th><th scope="col" className="wb-num">Clicks</th><th scope="col" className="wb-num">Spent</th><th scope="col" className="wb-num">Leads</th><th scope="col" className="wb-num">Came</th></tr></thead>
                    <tbody>
                      {d.keywords.map((k) => (
                        <tr key={k.id}>
                          <td>{k.text}{k.status === 'PAUSED' && <span className="crm-cell-sub"> · paused</span>}</td>
                          <td className="wb-num">{n0.format(k.clicks)}</td><td className="wb-num">{money.format(k.spend)}</td>
                          <td className="wb-num">{k.leads}</td><td className="wb-num">{k.came}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
              <span className="crm-sub">Leads and patients per keyword come from WhatsApp codes and lead forms; website forms count for the campaign.</span>
            </section>

            <section className="crm-card mad-sec">
              <div className="so-bar"><h2 className="crm-h2" style={{ margin: 0 }}>What people typed</h2><span className="crm-sub">Block searches that waste money</span></div>
              {d.searches.length === 0 ? <span className="crm-sub">No searches in these days yet.</span> : (
                <div className="crm-table-wrap">
                  <table className="crm-table">
                    <thead><tr><th scope="col">Search</th><th scope="col" className="wb-num">Clicks</th><th scope="col" className="wb-num">Spent</th><th scope="col"><span className="sr-only">Action</span></th></tr></thead>
                    <tbody>
                      {d.searches.map((s) => (
                        <tr key={s.text}>
                          <td>{s.text}</td><td className="wb-num">{n0.format(s.clicks)}</td><td className="wb-num">{money.format(s.spend)}</td>
                          <td className="gads-acts">
                            {s.blocked ? <span className="crm-sub">Blocked</span> : s.isKeyword ? <span className="crm-sub">Keyword</span> : editor && (
                              <>
                                <button type="button" className="crm-btn is-secondary is-sm" disabled={busy != null} onClick={() => void term(s.text, 'keyword')}><Plus size={13} aria-hidden /> Keyword</button>
                                <button type="button" className="crm-btn is-secondary is-sm gads-block" disabled={busy != null} onClick={() => void term(s.text, 'block')}><Ban size={13} aria-hidden /> Block</button>
                              </>
                            )}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
              {d.blocked.length > 0 && <span className="crm-sub">Never shown for: {d.blocked.join(', ')}</span>}
            </section>
          </div>

          <section className="crm-card mad-sec">
            <h2 className="crm-h2">Leads from this campaign</h2>
            {d.leads.length === 0 ? <span className="crm-sub">No leads from this campaign in these 14 days.</span> : (
              <div className="crm-table-wrap">
                <table className="crm-table">
                  <thead><tr><th scope="col">Lead</th><th scope="col">How they came</th><th scope="col">Keyword</th><th scope="col">Stage</th><th scope="col">Told Google</th></tr></thead>
                  <tbody>
                    {d.leads.map((l) => (
                      <tr key={l.id}>
                        <td><a className="mad-name" href={`/admin/leads?id=${l.id}`}>{l.name ?? 'Lead'}</a><span className="crm-cell-sub" style={{ display: 'block' }}>{dayIst.format(new Date(l.at))}</span></td>
                        <td><span className={`gads-how ${HOW[l.channel]?.cls ?? ''}`}>{HOW[l.channel]?.label ?? l.channel}</span></td>
                        <td>{l.keyword ?? <span className="crm-sub">—</span>}</td>
                        <td>{stageLabel(l.status)}</td>
                        <td className="crm-sub" title={l.googleError ?? undefined}>{l.toldGoogle ? TOLD[l.toldGoogle] : 'Sent once they come'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
        </div>

        <aside className="mad-side">
          <section className="crm-card mad-sec">
            <h2 className="crm-h2">Budget</h2>
            <div style={{ fontSize: 22, fontWeight: 800 }}>
              <GBudgetCell value={c.dailyBudget} shared={c.sharedBudget} money={money} canEdit={editor} onSave={saveBudget} />
            </div>
            <span className="crm-sub">
              {c.sharedBudget ? 'Shared with other campaigns: change it in Google Ads.' : 'Per day. Changes in Google Ads straight away; raising it by more than half asks again.'}
              {c.end ? (c.state === 'ended' ? ` Ended ${gDay(c.end)}.` : ` Ends ${gDay(c.end)}.`) : ' No end date.'}
            </span>
          </section>
          <section className="crm-card mad-sec">
            <h2 className="crm-h2">Changes</h2>
            {d.changes.length === 0 ? <span className="crm-sub">Nothing changed from NexMarket yet.</span> : (
              <ul className="mad-history">
                {d.changes.map((x, i) => <li key={i}><strong>{dayIst.format(new Date(x.at))}</strong> · {x.text} <span className="crm-sub">by {x.byName ?? x.by}</span></li>)}
              </ul>
            )}
          </section>
        </aside>
      </div>
    </div>
  );
}
