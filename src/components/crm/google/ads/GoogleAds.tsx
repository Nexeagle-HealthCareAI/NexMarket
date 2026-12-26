'use client';

import { useCallback, useEffect, useState } from 'react';
import { useSearchParams } from 'next/navigation';
import { AlertTriangle, ExternalLink, PenLine, Plus, RefreshCw, Route, Trash2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Pill, Skeleton, friendlyError } from '@/components/crm/ui';
import { place } from '@/lib/crm/access';
import { rangeDays, type DateRangeValue } from '@/components/crm/DateRange';
import { costTone, n0 } from '@/components/crm/social/SocialAds';
import { moneyFmt } from '@/components/crm/social/shared';
import { DRAFT_STATUS, GOAL_TEXT, REASON_TEXT, STATUS_TEXT, gDay, putGBudget, type GDraftRow, type GMeta, type GRow } from './types';
import { GAdsCampaign } from './GAdsCampaign';
import { GAdsEditor } from './GAdsEditor';
import { GAdsApprove } from './GAdsApprove';
import { GAdsLeads } from './GAdsLeads';
import './gads.css';

interface Res {
  from: string; to: string; currency: string; account?: string | null; error?: string | null; rows: GRow[]; drafts: GDraftRow[];
  totals: {
    spend: number; leads: number; came: number; admitted: number; calls: number; clicks: number; byWhatsApp: number; byForm: number; byLeadForm: number;
    running: number; dailyRunning: number; costPerLead?: number | null; costPerPatient?: number | null;
  };
}
type View = { kind: 'list' } | { kind: 'campaign'; id: string } | { kind: 'edit'; id: string } | { kind: 'approve'; id: string } | { kind: 'leads' };

/**
 * Google → Google Ads: the hospital's Google Ads run from the CRM. Each campaign's switch and budget change it on Google
 * straight away; spend comes from Google, leads and patients from the CRM. New Search campaigns are made here, checked,
 * approved by the doctor and only then sent to Google.
 */
export function GoogleAds({ range, toast }: { range: DateRangeValue; toast: (m: string) => void }) {
  const params = useSearchParams();
  const [meta, setMeta] = useState<GMeta | null>(null);
  const [metaErr, setMetaErr] = useState<string | null>(null);
  const [view, setView] = useState<View>(() => (params.get('draft') ? { kind: 'approve', id: params.get('draft')! } : { kind: 'list' }));
  const loadMeta = useCallback(async () => {
    try { setMeta(await crm.get<GMeta>('/api/v1/google/ads/meta')); setMetaErr(null); } catch (e) { setMetaErr(friendlyError(e)); }
  }, []);
  useEffect(() => { const t = setTimeout(() => void loadMeta(), 0); return () => clearTimeout(t); }, [loadMeta]);
  const back = useCallback(() => setView({ kind: 'list' }), []);

  if (metaErr && !meta) return <ErrorBox message={metaErr} onRetry={loadMeta} />;
  if (!meta) return <Skeleton h={520} />;
  if (view.kind === 'campaign') return <GAdsCampaign id={view.id} meta={meta} toast={toast} onBack={back} />;
  if (view.kind === 'edit') return <GAdsEditor id={view.id} meta={meta} toast={toast} onBack={back} onApprove={(id) => setView({ kind: 'approve', id })} />;
  if (view.kind === 'approve') return <GAdsApprove id={view.id} meta={meta} toast={toast} onBack={back} onEdit={(id) => setView({ kind: 'edit', id })} onCampaign={(id) => setView({ kind: 'campaign', id })} />;
  if (view.kind === 'leads') return <GAdsLeads meta={meta} toast={toast} onBack={back} onMeta={loadMeta} />;
  return <GAdsList range={range} meta={meta} toast={toast} onOpen={setView} />;
}

function GAdsList({ range, meta, toast, onOpen }: { range: DateRangeValue; meta: GMeta; toast: (m: string) => void; onOpen: (v: View) => void }) {
  const [filter, setFilter] = useState<'all' | 'on' | 'off' | 'ended'>('all');
  const [data, setData] = useState<Res | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState<string | null>(null);
  const r = rangeDays(range);
  const qs = r ? `?from=${r.from}&to=${r.to}` : '';
  const load = useCallback(async () => {
    setLoading(true);
    try { setData(await crm.get<Res>(`/api/v1/google/ads/campaigns${qs}`)); setError(null); } catch (e) { setError(friendlyError(e)); } finally { setLoading(false); }
  }, [qs]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const editor = meta.canEdit;
  const money0 = moneyFmt(data?.currency ?? meta.currency, 0);
  const newDraft = async () => {
    setBusy('new');
    try { const d = await crm.post<{ id: string }>('/api/v1/google/ads/drafts', {}); onOpen({ kind: 'edit', id: d.id }); } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };
  const toggle = async (row: GRow) => {
    const on = row.status !== 'ENABLED';
    if (on && !window.confirm(`Switch "${row.name}" on? It starts spending${row.dailyBudget ? ` up to ${money0.format(row.dailyBudget)} a day` : ''}.`)) return;
    setBusy(row.id);
    try {
      await crm.post(`/api/v1/google/ads/campaigns/${row.id}/status`, { on });
      setData((d) => (d ? { ...d, rows: d.rows.map((x) => (x.id === row.id ? { ...x, status: on ? 'ENABLED' : 'PAUSED', state: x.state === 'ended' ? 'ended' : on ? 'on' : 'off' } : x)) } : d));
      toast(on ? 'Switched on in Google Ads.' : 'Paused in Google Ads.');
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };
  const saveBudget = async (row: GRow, daily: number) => {
    setBusy(row.id);
    try {
      if (!(await putGBudget(row.id, daily))) return false;
      setData((d) => (d ? { ...d, rows: d.rows.map((x) => (x.id === row.id ? { ...x, dailyBudget: daily } : x)) } : d));
      toast('Budget changed in Google Ads.');
      return true;
    } catch (e) { toast(friendlyError(e)); return false; } finally { setBusy(null); }
  };
  const delDraft = async (d: GDraftRow) => {
    if (!window.confirm(`Delete the draft "${d.name}"? Nothing was sent to Google.`)) return;
    try { await crm.del(`/api/v1/google/ads/drafts/${d.id}`); setData((x) => (x ? { ...x, drafts: x.drafts.filter((y) => y.id !== d.id) } : x)); } catch (e) { toast(friendlyError(e)); }
  };

  const t = data?.totals;
  const order = { on: 0, off: 1, ended: 2 } as const;
  const rows = (data?.rows ?? []).filter((x) => filter === 'all' || x.state === filter)
    .sort((a, b) => order[a.state] - order[b.state] || (a.costPerPatient ?? 1e12) - (b.costPerPatient ?? 1e12) || b.spend - a.spend);
  const count = (k: 'on' | 'off' | 'ended') => data?.rows.filter((x) => x.state === k).length ?? 0;
  const notOn = !meta.ready || (data?.error ?? '').includes('switched on') || (data?.error ?? '').includes('not yet enabled');

  return (
    <div className="so-ads">
      <div className="so-bar">
        <button type="button" className="crm-btn is-secondary is-sm" disabled={loading} onClick={() => void load()}><RefreshCw size={14} aria-hidden /> Refresh</button>
        <span style={{ flex: 1 }} />
        <a className="wa-link so-ext" href="https://ads.google.com/" target="_blank" rel="noopener noreferrer">Open Google Ads <ExternalLink size={13} aria-hidden /></a>
        <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onOpen({ kind: 'leads' })}><Route size={15} aria-hidden /> How leads are counted</button>
        {editor && <button type="button" className="crm-btn is-sm" disabled={busy === 'new'} onClick={() => void newDraft()}><Plus size={15} aria-hidden /> New Search campaign</button>}
      </div>

      {!meta.ready && <div className="mad-banner"><AlertTriangle size={18} aria-hidden /><span><strong>Google Ads isn&apos;t connected.</strong> {meta.problem}</span></div>}
      {meta.ready && notOn && data?.error && (
        <div className="mad-banner">
          <AlertTriangle size={18} aria-hidden />
          <span><strong>The Google Ads account isn&apos;t switched on yet.</strong> {data.error} Until then campaigns made here are saved, checked and approved, but can&apos;t spend.</span>
          <a className="crm-btn is-secondary is-sm" href="https://ads.google.com/aw/billing/summary" target="_blank" rel="noopener noreferrer">Open billing <ExternalLink size={13} aria-hidden /></a>
        </div>
      )}
      {meta.ready && !notOn && data?.error && <div className="ld-banner"><span><strong>Couldn&apos;t read all of the Ads account.</strong> {data.error}</span></div>}

      {!data || !t ? <Skeleton h={420} /> : (
        <>
          <div className="crm-kpis">
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Spent</span><span className="crm-kpi-value">{money0.format(t.spend)}</span><span className="crm-sub">{t.running ? `${money0.format(t.dailyRunning)} a day across ${t.running} running` : 'Nothing running now'}</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Leads in the CRM</span><span className="crm-kpi-value">{n0.format(t.leads)}</span><span className="crm-sub">{n0.format(t.byWhatsApp)} WhatsApp · {n0.format(t.byForm)} website form · {n0.format(t.byLeadForm)} lead form</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Came to the {place()}</span><span className="crm-kpi-value">{n0.format(t.came)}</span><span className="crm-sub">{n0.format(t.admitted)} admitted · {n0.format(t.calls)} calls from ads</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Cost per patient</span><span className="crm-kpi-value" style={{ color: costTone(t.costPerPatient) }}>{t.costPerPatient != null ? money0.format(t.costPerPatient) : '—'}</span><span className="crm-sub">{t.costPerLead != null ? `${money0.format(t.costPerLead)} per lead` : 'Spend ÷ patients who came'}</span></div>
          </div>

          {data.drafts.length > 0 && (
            <section className="crm-card so-card">
              <div className="so-bar"><h2 className="crm-h2" style={{ margin: 0 }}>Not on Google yet</h2><span className="crm-sub">Drafts made here. The doctor approves each one before it can spend.</span></div>
              <ul className="mad-drafts">
                {data.drafts.map((d) => {
                  const st = DRAFT_STATUS[d.status] ?? DRAFT_STATUS.draft;
                  const open = () => onOpen(d.status === 'review' || d.status === 'failed' ? { kind: 'approve', id: d.id } : { kind: 'edit', id: d.id });
                  return (
                    <li key={d.id}>
                      <span className="gads-type">Search</span>
                      <button type="button" className="mad-name" onClick={open}>{d.name}</button>
                      <Pill tone={st.tone} dot>{st.label}</Pill>
                      <span className="crm-sub">
                        {GOAL_TEXT[d.goal] ?? d.goal} · {money0.format(d.dailyBudget)} a day{d.maxSpend != null ? ` · at most ${money0.format(d.maxSpend)}` : ''}
                        {d.status === 'changes' && d.reviewNote ? ` · "${d.reviewNote}"` : ''}{d.status === 'failed' && d.error ? ` · ${d.error}` : ''}
                      </span>
                      <span style={{ flex: 1 }} />
                      <button type="button" className="crm-btn is-secondary is-sm" onClick={open}><PenLine size={14} aria-hidden /> {d.status === 'review' ? 'Open' : editor ? 'Edit' : 'Open'}</button>
                      {editor && d.status !== 'review' && <button type="button" className="crm-btn is-secondary is-sm" aria-label={`Delete ${d.name}`} onClick={() => void delDraft(d)}><Trash2 size={14} aria-hidden /></button>}
                    </li>
                  );
                })}
              </ul>
            </section>
          )}

          <section className="crm-card so-card">
            <div className="so-bar">
              <h2 className="crm-h2" style={{ margin: 0 }}>Campaigns</h2>
              <div className="crm-chips">
                <button type="button" className="crm-chip" aria-pressed={filter === 'all'} onClick={() => setFilter('all')}>All {data.rows.length}</button>
                <button type="button" className="crm-chip" aria-pressed={filter === 'on'} onClick={() => setFilter('on')}>Running {count('on')}</button>
                <button type="button" className="crm-chip" aria-pressed={filter === 'off'} onClick={() => setFilter('off')}>Paused {count('off')}</button>
                {count('ended') > 0 && <button type="button" className="crm-chip" aria-pressed={filter === 'ended'} onClick={() => setFilter('ended')}>Ended {count('ended')}</button>}
              </div>
              <span className="crm-sub" style={{ marginLeft: 'auto' }}>Running first; cheapest per patient first</span>
            </div>
            {rows.length === 0 ? <Empty title="No campaigns here">{editor ? 'Press New Search campaign to make one.' : 'Campaigns in the Google Ads account appear here.'}</Empty> : (
              <div className="crm-table-wrap">
                <table className="crm-table mad-table">
                  <thead>
                    <tr>
                      <th scope="col">On</th><th scope="col">Campaign</th><th scope="col" className="wb-num">Daily budget</th><th scope="col" className="wb-num">Spent</th>
                      <th scope="col" className="wb-num">Clicks</th><th scope="col" className="wb-num">Calls</th><th scope="col" className="wb-num">Leads</th>
                      <th scope="col" className="wb-num">Came</th><th scope="col" className="wb-num">Per patient</th>
                    </tr>
                  </thead>
                  <tbody>
                    {rows.map((x) => (
                      <tr key={x.id}>
                        <td>
                          {x.state === 'ended' ? <Pill tone="neutral">Ended</Pill> : (
                            <button type="button" role="switch" aria-checked={x.status === 'ENABLED'} aria-label={`Run ${x.name}`} className="mad-switch"
                              disabled={!editor || busy === x.id} onClick={() => void toggle(x)}><span /></button>
                          )}
                        </td>
                        <td>
                          <button type="button" className="mad-name" onClick={() => onOpen({ kind: 'campaign', id: x.id })}>{x.name}</button>
                          <span className="crm-cell-sub" style={{ display: 'block' }}>
                            {x.channel === 'SEARCH' ? 'Search' : x.channel.charAt(0) + x.channel.slice(1).toLowerCase().replace(/_/g, ' ')} · {STATUS_TEXT[x.primary ?? ''] ?? (x.status === 'ENABLED' ? 'Running' : 'Paused')}
                            {x.reasons.length > 0 && x.primary !== 'ELIGIBLE' && x.primary !== 'PAUSED' ? `: ${x.reasons.map((r) => REASON_TEXT[r] ?? r.toLowerCase().replace(/_/g, ' ')).slice(0, 2).join(', ')}` : ''}
                            {x.end ? ` · ${x.state === 'ended' ? 'ended' : 'ends'} ${gDay(x.end)}` : ''}
                          </span>
                        </td>
                        <td className="wb-num"><GBudgetCell value={x.dailyBudget} shared={x.sharedBudget} money={money0} canEdit={editor && busy !== x.id && x.state !== 'ended'} onSave={(v) => saveBudget(x, v)} /></td>
                        <td className="wb-num">{money0.format(x.spend)}</td>
                        <td className="wb-num">{n0.format(x.clicks)}</td>
                        <td className="wb-num">{n0.format(x.calls)}</td>
                        <td className="wb-num">{n0.format(x.leads)}</td>
                        <td className="wb-num">{n0.format(x.came)}</td>
                        <td className="wb-num"><strong style={{ color: costTone(x.costPerPatient) }}>{x.costPerPatient != null ? money0.format(x.costPerPatient) : '—'}</strong></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            <p className="crm-sub" style={{ margin: 0 }}>
              Spend, clicks and calls come from Google Ads; leads and patients from the CRM (WhatsApp chats with a Google ad code, website forms and lead forms).
              The switch and budget change the campaign on Google straight away: switching on asks first, and a raise of more than half asks twice. Payment stays in Google Ads&apos; billing.
            </p>
          </section>
        </>
      )}
    </div>
  );
}

export function GBudgetCell({ value, shared, money, canEdit: editor, onSave }: { value?: number | null; shared: boolean; money: Intl.NumberFormat; canEdit: boolean; onSave: (v: number) => Promise<boolean> }) {
  const [editing, setEditing] = useState(false);
  const [v, setV] = useState('');
  if (value == null) return <span className="crm-sub">—</span>;
  if (shared || !editor) return <span title={shared ? 'Shared with other campaigns: change it in Google Ads' : undefined}>{money.format(value)}</span>;
  if (!editing) {
    return (
      <button type="button" className="mad-budget" onClick={() => { setV(String(Math.round(value))); setEditing(true); }} aria-label={`Change daily budget, now ${money.format(value)}`}>
        {money.format(value)} <PenLine size={13} aria-hidden />
      </button>
    );
  }
  const save = async () => { const n = Math.round(Number(v)); if (!n || n === Math.round(value)) { setEditing(false); return; } if (await onSave(n)) setEditing(false); };
  return (
    <span className="mad-budget-edit">
      <input className="crm-input" inputMode="numeric" value={v} autoFocus aria-label="Daily budget" onChange={(e) => setV(e.target.value.replace(/[^\d]/g, ''))}
        onKeyDown={(e) => { if (e.key === 'Enter') void save(); if (e.key === 'Escape') setEditing(false); }} />
      <button type="button" className="crm-btn is-sm" onClick={() => void save()}>Save</button>
    </span>
  );
}
