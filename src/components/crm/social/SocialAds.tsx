'use client';

import { useCallback, useEffect, useMemo, useState } from 'react';
import { AlertTriangle, ExternalLink, PenLine, Plus, RefreshCw, Trash2, Wand2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Pill, Skeleton, friendlyError } from '@/components/crm/ui';
import { canEdit, place, useAccess } from '@/lib/crm/access';
import { moneyFmt } from './shared';
import { AdEditor, AdCheckView } from './AdEditor';
import { AdCampaign, AdRules } from './AdCampaign';

export interface CampaignRow {
  id: string; name: string; status: 'ACTIVE' | 'PAUSED'; effective?: string | null; goal: string; dailyBudget?: number | null; budgetLevel?: 'campaign' | 'adset' | null;
  lifetime: boolean; startTime?: string | null; stopTime?: string | null; ended?: boolean; spend: number; impressions: number; clicks: number; metaLeads: number; chats: number;
  crmLeads: number; arrived: number; admitted: number; costPerLead?: number | null; costPerPatient?: number | null; metaAdId?: string | null; code?: string | null;
}
interface Draft { id: string; name: string; goal: string; status: string; error?: string | null; dailyBudget: number; updatedAt: string }
interface Res {
  from: string; to: string; currency: string; error?: string | null; adAccount?: string | null; rows: CampaignRow[]; drafts: Draft[];
  recent: { campaignId: string; campaignName?: string | null; kind: string; text: string; at: string }[];
  totals: { spend: number; leads: number; chats: number; formLeads: number; crmLeads: number; came: number; admitted: number; running: number; dailyRunning: number; ended?: number; costPerLead?: number | null; costPerPatient?: number | null };
}
type View = { kind: 'list' } | { kind: 'edit'; id: string } | { kind: 'check'; id: string } | { kind: 'campaign'; id: string } | { kind: 'rules' };

export const GOALS: Record<string, { label: string; bg: string; fg: string }> = {
  whatsapp: { label: 'WhatsApp chats', bg: 'var(--ok-soft)', fg: 'var(--ok-ink)' },
  form: { label: 'Lead form', bg: 'var(--accent-soft)', fg: 'var(--accent-ink)' },
  calls: { label: 'Calls', bg: 'var(--warn-soft)', fg: 'var(--warn-ink)' },
  web: { label: 'Website visits', bg: 'var(--grey-soft)', fg: 'var(--text-2)' },
  messenger: { label: 'Messenger chats', bg: 'var(--grey-soft)', fg: 'var(--text-2)' },
  reach: { label: 'Reach', bg: 'var(--grey-soft)', fg: 'var(--text-2)' },
  engagement: { label: 'Engagement', bg: 'var(--grey-soft)', fg: 'var(--text-2)' },
  other: { label: 'Other', bg: 'var(--grey-soft)', fg: 'var(--text-2)' },
};
export function GoalPill({ goal }: { goal: string }) {
  const g = GOALS[goal] ?? GOALS.other;
  return <span className="mad-goal" style={{ background: g.bg, color: g.fg }}>{g.label}</span>;
}

const ymd = (d: Date) => new Date(d.getTime() + 5.5 * 3600e3).toISOString().slice(0, 10);
function range(key: string): { from: string; to: string } {
  const now = new Date();
  const today = ymd(now);
  const ago = (n: number) => ymd(new Date(now.getTime() - n * 864e5));
  const ist = new Date(now.getTime() + 5.5 * 3600e3);
  const y = ist.getUTCFullYear(), m = ist.getUTCMonth();
  const iso = (yy: number, mm: number, dd: number) => new Date(Date.UTC(yy, mm, dd)).toISOString().slice(0, 10);
  switch (key) {
    case '7': return { from: ago(6), to: today };
    case 'month': return { from: iso(y, m, 1), to: today };
    case 'last': return { from: iso(y, m - 1, 1), to: iso(y, m, 0) };
    case '90': return { from: ago(89), to: today };
    default: return { from: ago(29), to: today };
  }
}
const PRESETS = [{ k: '7', l: 'Last 7 days' }, { k: '30', l: 'Last 30 days' }, { k: 'month', l: 'This month' }, { k: 'last', l: 'Last month' }, { k: '90', l: 'Last 90 days' }];
export const n0 = new Intl.NumberFormat('en-IN');
const dayFmt = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'Asia/Kolkata' });
export const day = (iso?: string | null) => (iso ? dayFmt.format(new Date(iso)) : '');
export const costTone = (v?: number | null) => (v == null ? 'var(--text-2)' : v <= 1500 ? 'var(--ok-ink)' : v <= 2500 ? 'var(--warn-ink)' : 'var(--bad)');

const STATUS_TEXT: Record<string, string> = {
  ACTIVE: 'Running', PAUSED: 'Paused', CAMPAIGN_PAUSED: 'Paused', ADSET_PAUSED: 'Ad set paused', IN_PROCESS: 'Meta is setting it up', WITH_ISSUES: 'Has a problem in Meta',
  PENDING_REVIEW: 'Meta is reviewing it', DISAPPROVED: 'Meta rejected an ad', PENDING_BILLING_INFO: 'Needs payment details in Meta', PREAPPROVED: 'Approved, starting soon',
};

/**
 * Social → Ads: the Meta ad account run from the CRM. Each campaign's switch and budget change it on Meta straight
 * away; spend comes from Meta, and leads and patients from the CRM. New ads are made here and checked before they spend.
 */
export function SocialAds({ hasAds, isAdmin, onSetup, toast }: { hasAds: boolean; isAdmin: boolean; onSetup: () => void; toast: (m: string) => void }) {
  const [view, setView] = useState<View>({ kind: 'list' });
  const { access } = useAccess();
  const editor = canEdit(access, 'social');
  const back = useCallback(() => setView({ kind: 'list' }), []);

  if (!hasAds) {
    return (
      <section className="crm-card">
        <Empty title="No ad account connected">
          <span className="crm-sub">Connect the {place()}&apos;s Meta ad account to run campaigns from here: switch them on and off, change budgets, make new ads and see how many patients each one brought.</span>
          {isAdmin && <button type="button" className="crm-btn is-sm" onClick={onSetup}>Open Setup</button>}
        </Empty>
      </section>
    );
  }
  if (view.kind === 'edit') return <AdEditor id={view.id} canEdit={editor} toast={toast} onBack={back} onCheck={(id) => setView({ kind: 'check', id })} onOpen={(id) => setView({ kind: 'edit', id })} />;
  if (view.kind === 'check') return <AdCheckView id={view.id} canEdit={editor} toast={toast} onBack={() => setView({ kind: 'edit', id: view.id })} onDone={back} />;
  if (view.kind === 'campaign') return <AdCampaign id={view.id} canEdit={editor} toast={toast} onBack={back} />;
  if (view.kind === 'rules') return <AdRules canEdit={editor} toast={toast} onBack={back} />;
  return <AdsList canEdit={editor} toast={toast} onOpen={setView} />;
}

function AdsList({ canEdit: editor, toast, onOpen }: { canEdit: boolean; toast: (m: string) => void; onOpen: (v: View) => void }) {
  const [preset, setPreset] = useState('30');
  const [filter, setFilter] = useState<'all' | 'on' | 'off' | 'ended'>('all');
  const [data, setData] = useState<Res | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState<string | null>(null);
  const r = useMemo(() => range(preset), [preset]);
  const load = useCallback(async () => {
    setLoading(true);
    try { setData(await crm.get<Res>(`/api/v1/social/meta-ads/campaigns?from=${r.from}&to=${r.to}`)); setError(null); } catch (e) { setError(friendlyError(e)); } finally { setLoading(false); }
  }, [r]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const newAd = async () => {
    setBusy('new');
    try { const a = await crm.post<{ id: string }>('/api/v1/social/meta-ads/ads', {}); onOpen({ kind: 'edit', id: a.id }); } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };
  const toggle = async (row: CampaignRow) => {
    const on = row.status !== 'ACTIVE';
    if (on && !window.confirm(row.ended ? `"${row.name}" ended on ${day(row.stopTime)}. Switching it on won't make it spend until its end date is moved in Ads Manager. Switch it on anyway?` : `Switch "${row.name}" on? It starts spending${row.dailyBudget ? ` up to ${money0.format(row.dailyBudget)} a day` : ''}.`)) return;
    setBusy(row.id);
    try {
      await crm.post(`/api/v1/social/meta-ads/campaigns/${row.id}/status`, { on });
      setData((d) => (d ? { ...d, rows: d.rows.map((x) => (x.id === row.id ? { ...x, status: on ? 'ACTIVE' : 'PAUSED', effective: on ? 'ACTIVE' : 'PAUSED' } : x)) } : d));
      toast(on ? 'Switched on.' : 'Paused.');
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(null); }
  };
  const saveBudget = async (row: CampaignRow, daily: number) => {
    setBusy(row.id);
    try {
      if (!(await putBudget(row.id, daily))) return false;
      setData((d) => (d ? { ...d, rows: d.rows.map((x) => (x.id === row.id ? { ...x, dailyBudget: daily } : x)) } : d));
      toast('Budget changed on Meta.');
      return true;
    } catch (e) { toast(friendlyError(e)); return false; } finally { setBusy(null); }
  };
  const delDraft = async (d: Draft) => {
    if (!window.confirm(`Delete the draft "${d.name}"? Nothing was sent to Meta.`)) return;
    try { await crm.del(`/api/v1/social/meta-ads/ads/${d.id}`); setData((x) => (x ? { ...x, drafts: x.drafts.filter((y) => y.id !== d.id) } : x)); } catch (e) { toast(friendlyError(e)); }
  };

  const money0 = moneyFmt(data?.currency ?? 'INR', 0);
  if (error && !data) return <ErrorBox message={error} onRetry={load} />;
  const t = data?.totals;
  const state = (x: CampaignRow) => (x.ended ? 'ended' : x.status === 'ACTIVE' ? 'on' : 'off');
  const order = { on: 0, off: 1, ended: 2 } as const;
  const rows = (data?.rows ?? [])
    .filter((x) => filter === 'all' || state(x) === filter)
    .sort((a, b) => order[state(a)] - order[state(b)] || (a.costPerPatient ?? 1e12) - (b.costPerPatient ?? 1e12) || b.spend - a.spend);
  const count = (k: 'on' | 'off' | 'ended') => data?.rows.filter((x) => state(x) === k).length ?? 0;

  return (
    <div className="so-ads">
      <div className="so-bar">
        <div className="crm-chips">
          {PRESETS.map((p) => <button key={p.k} type="button" className="crm-chip" aria-pressed={preset === p.k} onClick={() => setPreset(p.k)}>{p.l}</button>)}
        </div>
        <button type="button" className="crm-btn is-secondary is-sm" disabled={loading} onClick={() => void load()}><RefreshCw size={14} aria-hidden /> Refresh</button>
        <span style={{ flex: 1 }} />
        <a className="wa-link so-ext" href="https://adsmanager.facebook.com/" target="_blank" rel="noopener noreferrer">Open Ads Manager <ExternalLink size={13} aria-hidden /></a>
        <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onOpen({ kind: 'rules' })}><Wand2 size={15} aria-hidden /> Automatic rules</button>
        {editor && <button type="button" className="crm-btn is-sm" disabled={busy === 'new'} onClick={() => void newAd()}><Plus size={15} aria-hidden /> New ad</button>}
      </div>

      {data?.error && <div className="ld-banner"><span><strong>Couldn&apos;t read all of the ad account.</strong> {data.error}</span></div>}
      {data?.recent.map((x) => (
        <div key={x.at + x.campaignId} className="mad-banner">
          <AlertTriangle size={18} aria-hidden />
          <span><strong>{x.kind === 'alert' ? 'Rule alert' : 'Changed by a rule'} {day(x.at)}:</strong> &ldquo;{x.campaignName}&rdquo; · {x.text}</span>
          <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onOpen({ kind: 'campaign', id: x.campaignId })}>Open</button>
        </div>
      ))}

      {!data || !t ? <Skeleton h={420} /> : (
        <>
          <div className="crm-kpis">
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Spent</span><span className="crm-kpi-value">{money0.format(t.spend)}</span><span className="crm-sub">{t.running ? `${money0.format(t.dailyRunning)} a day across ${t.running} running` : 'Nothing running now'}</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Leads</span><span className="crm-kpi-value">{n0.format(t.leads)}</span><span className="crm-sub" title="Each campaign counts the higher of Meta's figure and the CRM's.">{n0.format(t.crmLeads)} reached the CRM · Meta counts {n0.format(t.chats)} WhatsApp chats and {n0.format(t.formLeads)} form entries</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Came to the {place()}</span><span className="crm-kpi-value">{n0.format(t.came)}</span><span className="crm-sub">{n0.format(t.admitted)} admitted</span></div>
            <div className="crm-card crm-kpi"><span className="crm-kpi-label">Cost per patient</span><span className="crm-kpi-value">{t.costPerPatient != null ? money0.format(t.costPerPatient) : '—'}</span><span className="crm-sub">{t.costPerLead != null ? `${money0.format(t.costPerLead)} per lead` : 'Spend ÷ patients who came'}</span></div>
          </div>

          {data.drafts.length > 0 && (
            <section className="crm-card so-card">
              <h2 className="crm-h2">Not on Meta yet</h2>
              <ul className="mad-drafts">
                {data.drafts.map((d) => (
                  <li key={d.id}>
                    <GoalPill goal={d.goal} />
                    <strong>{d.name}</strong>
                    {d.status === 'failed' ? <span className="wa-err"><AlertTriangle size={13} aria-hidden /> {d.error}</span> : <span className="crm-sub">Draft · {money0.format(d.dailyBudget)} a day · changed {day(d.updatedAt)}</span>}
                    <span style={{ flex: 1 }} />
                    <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onOpen({ kind: 'edit', id: d.id })}><PenLine size={14} aria-hidden /> {editor ? 'Edit' : 'Open'}</button>
                    {editor && <button type="button" className="crm-btn is-secondary is-sm" aria-label={`Delete ${d.name}`} onClick={() => void delDraft(d)}><Trash2 size={14} aria-hidden /></button>}
                  </li>
                ))}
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
              <span className="crm-sub" style={{ marginLeft: 'auto' }}>Running first, then paused and ended; cheapest per patient first</span>
            </div>
            {rows.length === 0 ? <Empty title="No campaigns here">{editor ? 'Press New ad to make one.' : 'Campaigns in the ad account appear here.'}</Empty> : (
              <div className="crm-table-wrap">
                <table className="crm-table mad-table">
                  <thead>
                    <tr>
                      <th scope="col">On</th><th scope="col">Campaign</th><th scope="col">Goal</th><th scope="col" className="wb-num">Daily budget</th>
                      <th scope="col" className="wb-num">Spent</th><th scope="col" className="wb-num">Leads</th><th scope="col" className="wb-num">Came in</th><th scope="col" className="wb-num">Per patient</th>
                    </tr>
                  </thead>
                  <tbody>
                    {rows.map((x) => (
                      <tr key={x.id}>
                        <td>
                          <button type="button" role="switch" aria-checked={x.status === 'ACTIVE'} aria-label={`Run ${x.name}`} className="mad-switch"
                            disabled={!editor || busy === x.id} onClick={() => void toggle(x)}><span /></button>
                        </td>
                        <td>
                          <button type="button" className="mad-name" onClick={() => onOpen({ kind: 'campaign', id: x.id })}>{x.name}</button>
                          <span className="crm-cell-sub" style={{ display: 'block' }}>
                            {x.ended ? `Ended ${day(x.stopTime)}` : <>{STATUS_TEXT[x.effective ?? ''] ?? x.effective ?? ''}{x.stopTime ? ` · ends ${day(x.stopTime)}` : ''}</>}{x.code ? ` · ${x.code}` : ''}
                          </span>
                        </td>
                        <td><GoalPill goal={x.goal} /></td>
                        <td className="wb-num"><BudgetCell row={x} money={money0} canEdit={editor && busy !== x.id} onSave={(v) => saveBudget(x, v)} /></td>
                        <td className="wb-num">{money0.format(x.spend)}</td>
                        <td className="wb-num">{n0.format(Math.max(x.metaLeads + x.chats, x.crmLeads))}</td>
                        <td className="wb-num">{n0.format(x.arrived)}</td>
                        <td className="wb-num"><strong style={{ color: costTone(x.costPerPatient) }}>{x.costPerPatient != null ? money0.format(x.costPerPatient) : '—'}</strong></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            <p className="crm-sub" style={{ margin: 0 }}>
              The switch and budget change the campaign on Meta straight away. Spend comes from Meta. Leads and &ldquo;Came in&rdquo; count WhatsApp chats and form entries from each campaign
              that reached the CRM, and those marked arrived or admitted. Payment method and invoices stay in Meta&apos;s billing.
            </p>
          </section>
        </>
      )}
    </div>
  );
}

/** The JSON body of an API error ("API … → 409: {…}"), when there is one. */
export function errorBody(e: unknown): { needsConfirm?: boolean; message?: string } | null {
  const m = e instanceof Error ? /→ \d{3}: (\{[\s\S]*\})$/.exec(e.message) : null;
  try { return m ? JSON.parse(m[1]) : null; } catch { return null; }
}

/** Saves a daily budget; a big raise asks once more. False when the person said no. */
export async function putBudget(id: string, daily: number): Promise<boolean> {
  try { await crm.put(`/api/v1/social/meta-ads/campaigns/${id}/budget`, { daily }); return true; }
  catch (e) {
    const body = errorBody(e);
    if (!body?.needsConfirm) throw e;
    if (!window.confirm(body.message ?? 'That is a big raise. Save it anyway?')) return false;
    await crm.put(`/api/v1/social/meta-ads/campaigns/${id}/budget`, { daily, confirm: true });
    return true;
  }
}

export function BudgetCell({ row, money, canEdit: editor, onSave }: { row: Pick<CampaignRow, 'dailyBudget' | 'budgetLevel' | 'lifetime'>; money: Intl.NumberFormat; canEdit: boolean; onSave: (v: number) => Promise<boolean> }) {
  const [editing, setEditing] = useState(false);
  const [v, setV] = useState('');
  if (row.lifetime) return <span className="crm-sub">Total budget</span>;
  if (row.dailyBudget == null) return <span className="crm-sub">—</span>;
  if (!row.budgetLevel || !editor) return <span title={row.budgetLevel ? undefined : 'Split over several ad sets: change it in Ads Manager'}>{money.format(row.dailyBudget)}</span>;
  if (!editing) {
    return (
      <button type="button" className="mad-budget" onClick={() => { setV(String(row.dailyBudget)); setEditing(true); }} aria-label={`Change daily budget, now ${money.format(row.dailyBudget)}`}>
        {money.format(row.dailyBudget)} <PenLine size={13} aria-hidden />
      </button>
    );
  }
  const save = async () => { const n = Math.round(Number(v)); if (!n || n === row.dailyBudget) { setEditing(false); return; } if (await onSave(n)) setEditing(false); };
  return (
    <span className="mad-budget-edit">
      <input className="crm-input" inputMode="numeric" value={v} autoFocus aria-label="Daily budget" onChange={(e) => setV(e.target.value.replace(/[^\d]/g, ''))}
        onKeyDown={(e) => { if (e.key === 'Enter') void save(); if (e.key === 'Escape') setEditing(false); }} />
      <button type="button" className="crm-btn is-sm" onClick={() => void save()}>Save</button>
    </span>
  );
}

export function StatusPill({ status, effective, ended }: { status: string; effective?: string | null; ended?: boolean }) {
  if (ended) return <Pill tone="neutral" dot>Ended</Pill>;
  const text = STATUS_TEXT[effective ?? ''] ?? (status === 'ACTIVE' ? 'Running' : 'Paused');
  const tone = effective && ['WITH_ISSUES', 'DISAPPROVED', 'PENDING_BILLING_INFO'].includes(effective) ? 'bad' : effective === 'PENDING_REVIEW' || effective === 'IN_PROCESS' ? 'warn' : status === 'ACTIVE' ? 'ok' : 'neutral';
  return <Pill tone={tone} dot>{text}</Pill>;
}
