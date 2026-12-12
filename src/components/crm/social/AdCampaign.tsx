'use client';

import { useCallback, useEffect, useState } from 'react';
import { ArrowLeft, ExternalLink, Play, Plus, Trash2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, Skeleton, friendlyError } from '@/components/crm/ui';
import { moneyFmt } from './shared';
import { BudgetCell, GoalPill, StatusPill, costTone, day, n0, putBudget } from './SocialAds';

export interface Rule {
  id: string; kind: 'pause' | 'raise' | 'alert'; isOn: boolean; campaignId?: string | null; campaignName?: string | null; minSpend: number; costPerPatient: number;
  windowDays: number; raisePercent: number; raiseCap: number; lastRunAt?: string | null; lastAction?: string | null; lastActionAt?: string | null; text: string;
}
interface Detail {
  id: string; name: string; status: 'ACTIVE' | 'PAUSED'; effective?: string | null; goal: string; dailyBudget?: number | null; budgetLevel?: 'campaign' | 'adset' | null; lifetime: boolean;
  startTime?: string | null; stopTime?: string | null; ended?: boolean; currency?: string | null; code?: string | null;
  days: { date: string; spend: number; leads: number; came: number }[];
  ads: { id: string; name?: string | null; status?: string | null; thumb?: string | null; spend: number; chats: number; metaLeads: number; crmLeads: number; came: number }[];
  totals: { spend: number; leads: number; came: number; costPerPatient?: number | null };
  changes: { kind: string; text: string; at: string; by: string }[]; rules: Rule[];
}

const shortDay = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'UTC' });

/** One campaign: switch and budget, 14 days of spend against patients, its ads, history and the rules on it. */
export function AdCampaign({ id, canEdit, toast, onBack }: { id: string; canEdit: boolean; toast: (m: string) => void; onBack: () => void }) {
  const [d, setD] = useState<Detail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const load = useCallback(async () => {
    try { setD(await crm.get<Detail>(`/api/v1/social/meta-ads/campaigns/${id}?days=14`)); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [id]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  if (error && !d) return <ErrorBox message={error} onRetry={load} />;
  if (!d) return <Skeleton h={600} />;
  const money = moneyFmt(d.currency ?? 'INR', 0);
  const maxSpend = Math.max(1, ...d.days.map((x) => x.spend));
  const toggle = async () => {
    const on = d.status !== 'ACTIVE';
    if (on && !window.confirm(`Switch "${d.name}" on? It starts spending${d.dailyBudget ? ` up to ${money.format(d.dailyBudget)} a day` : ''}.`)) return;
    setBusy(true);
    try { await crm.post(`/api/v1/social/meta-ads/campaigns/${id}/status`, { on }); toast(on ? 'Switched on.' : 'Paused.'); await load(); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const saveBudget = async (v: number) => {
    try { if (!(await putBudget(id, v))) return false; toast('Budget changed on Meta.'); await load(); return true; } catch (e) { toast(friendlyError(e)); return false; }
  };

  return (
    <div className="mad-page">
      <div className="mad-head">
        <button type="button" className="wa-link" onClick={onBack}><ArrowLeft size={15} aria-hidden /> Ads</button>
        <h2 className="crm-h1" style={{ margin: 0, fontSize: 24 }}>{d.name}</h2>
        <StatusPill status={d.status} effective={d.effective} ended={d.ended} />
        <GoalPill goal={d.goal} />
        <span style={{ flex: 1 }} />
        <a className="wa-link so-ext" href={`https://adsmanager.facebook.com/adsmanager/manage/campaigns?selected_campaign_ids=${d.id}`} target="_blank" rel="noopener noreferrer">Open in Ads Manager <ExternalLink size={13} aria-hidden /></a>
        {canEdit && <button type="button" className={`crm-btn${d.status === 'ACTIVE' ? ' is-secondary' : ''}`} disabled={busy} onClick={() => void toggle()}>{d.status === 'ACTIVE' ? 'Pause' : 'Switch on'}</button>}
      </div>

      <div className="mad-split">
        <div className="mad-main">
          <section className="crm-card mad-sec">
            <div className="so-bar">
              <h2 className="crm-h2" style={{ margin: 0, flex: 1 }}>Last 14 days</h2>
              <span className="crm-sub"><span className="mad-key is-bar" aria-hidden /> Spent per day <span className="mad-key is-dot" aria-hidden /> Patients who came in, by the day they first got in touch</span>
            </div>
            <div className="mad-chart" role="img" aria-label={`Spend per day over 14 days, ${money.format(d.totals.spend)} in all; ${d.totals.came} patients came in`}>
              {d.days.map((x) => (
                <div key={x.date} className="mad-bar-col" title={`${shortDay.format(new Date(x.date + 'T00:00:00Z'))}: ${money.format(x.spend)} · ${x.leads} leads · ${x.came} came in`}>
                  <span className={x.came ? 'mad-dot' : 'mad-dot is-empty'}>{x.came || ''}</span>
                  <div className="mad-bar" style={{ height: `${Math.round((x.spend / maxSpend) * 130)}px` }} />
                  <span className="mad-bar-day">{shortDay.format(new Date(x.date + 'T00:00:00Z')).split(' ')[0]}</span>
                </div>
              ))}
            </div>
            <div className="mad-stats">
              <div><span>Spent</span><strong>{money.format(d.totals.spend)}</strong></div>
              <div><span>Leads in the CRM</span><strong>{n0.format(d.totals.leads)}</strong></div>
              <div><span>Came in</span><strong>{n0.format(d.totals.came)}</strong></div>
              <div><span>Per patient</span><strong style={{ color: costTone(d.totals.costPerPatient) }}>{d.totals.costPerPatient != null ? money.format(d.totals.costPerPatient) : '—'}</strong></div>
            </div>
          </section>
          <AdRules campaign={{ id: d.id, name: d.name }} canEdit={canEdit} toast={toast} embedded />
        </div>

        <aside className="mad-side">
          <section className="crm-card mad-sec">
            <h2 className="crm-h2">Budget</h2>
            <div style={{ fontSize: 22, fontWeight: 800 }}>
              <BudgetCell row={d} money={money} canEdit={canEdit} onSave={saveBudget} />
            </div>
            <span className="crm-sub">
              {d.lifetime ? 'A total budget: change it in Ads Manager.' : d.budgetLevel ? 'Per day. Changes on Meta straight away; raising it by more than half asks again.' : 'Split over several ad sets: change it in Ads Manager.'}
              {d.stopTime ? (d.ended ? ` Ended ${day(d.stopTime)}.` : ` Ends ${day(d.stopTime)}.`) : ' No end date.'}
            </span>
            {d.code && <span className="crm-sub">Tracked code {d.code}</span>}
          </section>
          <section className="crm-card mad-sec">
            <h2 className="crm-h2">Ads in it</h2>
            {d.ads.length === 0 ? <span className="crm-sub">No ads.</span> : d.ads.map((a) => (
              <div key={a.id} className="mad-adrow">
                {a.thumb ? (
                  // eslint-disable-next-line @next/next/no-img-element
                  <img src={a.thumb} alt="" />
                ) : <span className="mad-adrow-ph" aria-hidden />}
                <div>
                  <strong>{a.name ?? a.id}</strong>
                  <span className="crm-sub">{money.format(a.spend)} · {n0.format(Math.max(a.chats + a.metaLeads, a.crmLeads))} leads · {n0.format(a.came)} came in</span>
                </div>
              </div>
            ))}
          </section>
          <section className="crm-card mad-sec">
            <h2 className="crm-h2">History</h2>
            {d.changes.length === 0 ? <span className="crm-sub">Nothing changed from NexMarket yet.</span> : (
              <ul className="mad-history">
                {d.changes.map((x, i) => <li key={i}><strong>{day(x.at)}</strong> · {x.text} <span className="crm-sub">by {x.by}</span></li>)}
              </ul>
            )}
          </section>
        </aside>
      </div>
    </div>
  );
}

const KINDS: { k: Rule['kind']; l: string }[] = [
  { k: 'pause', l: 'Pause when a patient costs too much' }, { k: 'raise', l: 'Raise the budget when patients come cheaply' }, { k: 'alert', l: 'Tell me when it spends with no leads' },
];

/** Automatic rules: checked every morning at 7:00 against patients in the CRM, which Meta's own rules can't see. */
export function AdRules({ campaign, canEdit, toast, onBack, embedded }: { campaign?: { id: string; name: string }; canEdit: boolean; toast: (m: string) => void; onBack?: () => void; embedded?: boolean }) {
  const [rules, setRules] = useState<Rule[] | null>(null);
  const [ranOn, setRanOn] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);
  const [busy, setBusy] = useState(false);
  const [form, setForm] = useState({ kind: 'pause' as Rule['kind'], minSpend: 3000, costPerPatient: 2500, windowDays: 7, raisePercent: 20, raiseCap: 1000, all: !campaign });
  const load = useCallback(async () => {
    try { const r = await crm.get<{ rules: Rule[]; ranOn?: string | null }>('/api/v1/social/meta-ads/rules'); setRules(r.rules); setRanOn(r.ranOn ?? null); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, []);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  const act = async (fn: () => Promise<{ rules: Rule[] }>, done?: string) => {
    setBusy(true);
    try { const r = await fn(); setRules(r.rules); if (done) toast(done); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const toggle = (r: Rule) => {
    if (!r.isOn && r.kind === 'raise' && !window.confirm('This rule raises budgets by itself, so it can spend more each day. Switch it on?')) return;
    void act(() => crm.put(`/api/v1/social/meta-ads/rules/${r.id}`, { isOn: !r.isOn }));
  };
  const add = () => void act(() => crm.post('/api/v1/social/meta-ads/rules', {
    kind: form.kind, minSpend: form.minSpend, costPerPatient: form.costPerPatient, windowDays: form.windowDays, raisePercent: form.raisePercent, raiseCap: form.raiseCap,
    campaignId: form.all || !campaign ? '' : campaign.id, campaignName: form.all || !campaign ? null : campaign.name,
  }), form.kind === 'raise' ? 'Added, switched off. Switch it on when you are happy with it.' : 'Rule added.').then(() => setAdding(false));
  const remove = (r: Rule) => { if (window.confirm('Delete this rule?')) void act(() => crm.del(`/api/v1/social/meta-ads/rules/${r.id}`)); };
  const runNow = async () => {
    if (!window.confirm('Check every rule now? They act for real: campaigns may be paused or budgets changed.')) return;
    setBusy(true);
    try {
      const r = await crm.post<{ done: string[] }>('/api/v1/social/meta-ads/rules/run', {});
      toast(r.done.length ? r.done.join(' · ') : 'Checked. Nothing needed changing.');
      await load();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  if (error && !rules) return <ErrorBox message={error} onRetry={load} />;
  const shown = (rules ?? []).filter((r) => !campaign || r.campaignId == null || r.campaignId === campaign.id);
  const set = (ch: Partial<typeof form>) => setForm((f) => ({ ...f, ...ch }));

  const body = (
    <section className="crm-card mad-sec">
      <div className="so-bar">
        <h2 className="crm-h2" style={{ margin: 0, flex: 1 }}>Automatic rules</h2>
        {canEdit && !embedded && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void runNow()}><Play size={14} aria-hidden /> Check now</button>}
      </div>
      <p className="crm-sub" style={{ margin: 0 }}>
        NexMarket checks these every morning at 7:00 against patients in the CRM and tells whoever made the rule what it changed.{ranOn ? ` Last checked ${ranOn.split('-').reverse().join('-')}.` : ''}
        {campaign ? ' Rules for all campaigns apply here too.' : ''}
      </p>
      {!rules ? <Skeleton h={120} /> : shown.length === 0 && !adding ? <Empty title="No rules yet">A good first rule pauses a campaign that has spent ₹3,000 with patients costing more than ₹2,500 each.</Empty> : (
        <ul className="mad-rules">
          {shown.map((r) => (
            <li key={r.id}>
              <button type="button" role="switch" aria-checked={r.isOn} aria-label="Rule on" className="mad-switch" disabled={!canEdit || busy} onClick={() => toggle(r)}><span /></button>
              <div>
                <span>{r.text}</span>
                <span className="crm-sub" style={{ display: 'block' }}>
                  {r.campaignId == null && campaign ? 'All campaigns · ' : ''}{r.lastAction ? `${day(r.lastActionAt)}: ${r.lastAction}` : r.lastRunAt ? `Checked ${day(r.lastRunAt)}, nothing to do` : 'Not used yet'}
                </span>
              </div>
              {canEdit && <button type="button" className="mad-x" aria-label="Delete rule" onClick={() => remove(r)}><Trash2 size={15} aria-hidden /></button>}
            </li>
          ))}
        </ul>
      )}
      {canEdit && !adding && <button type="button" className="crm-btn is-secondary is-sm" style={{ alignSelf: 'flex-start' }} onClick={() => setAdding(true)}><Plus size={14} aria-hidden /> Add a rule</button>}
      {canEdit && adding && (
        <div className="mad-rule-form">
          <label className="wa-field">
            <span className="wa-label">What it does</span>
            <select className="crm-select" value={form.kind} onChange={(e) => set({ kind: e.target.value as Rule['kind'] })}>
              {KINDS.map((k) => <option key={k.k} value={k.k}>{k.l}</option>)}
            </select>
          </label>
          {campaign && (
            <label className="mad-check"><input type="checkbox" checked={form.all} onChange={(e) => set({ all: e.target.checked })} /> For all campaigns, not only this one</label>
          )}
          <div className="mad-rule-grid">
            {form.kind !== 'raise' && <Num label="After spending (₹)" value={form.minSpend} onChange={(v) => set({ minSpend: v })} />}
            {form.kind !== 'alert' && <Num label={form.kind === 'pause' ? 'Pause above (₹ per patient)' : 'Raise below (₹ per patient)'} value={form.costPerPatient} onChange={(v) => set({ costPerPatient: v })} />}
            {form.kind === 'raise' && <Num label="Raise by (%)" value={form.raisePercent} onChange={(v) => set({ raisePercent: v })} />}
            {form.kind === 'raise' && <Num label="Never above (₹ a day)" value={form.raiseCap} onChange={(v) => set({ raiseCap: v })} />}
            <Num label="Looking at the last (days)" value={form.windowDays} onChange={(v) => set({ windowDays: v })} />
          </div>
          {form.kind === 'raise' && <span className="crm-sub">Raises at most once every 3 days, only with at least 2 patients, and starts switched off.</span>}
          <div className="mad-actions">
            <button type="button" className="crm-btn is-sm" disabled={busy} onClick={add}>Add rule</button>
            <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setAdding(false)}>Cancel</button>
          </div>
        </div>
      )}
    </section>
  );
  if (embedded) return body;
  return (
    <div className="mad-page mad-narrow">
      <div className="mad-head">
        <button type="button" className="wa-link" onClick={onBack}><ArrowLeft size={15} aria-hidden /> Ads</button>
      </div>
      {body}
    </div>
  );
}

function Num({ label, value, onChange }: { label: string; value: number; onChange: (v: number) => void }) {
  return (
    <label className="wa-field">
      <span className="wa-label">{label}</span>
      <input className="crm-input" inputMode="numeric" value={value || ''} onChange={(e) => onChange(Number(e.target.value.replace(/[^\d]/g, '')) || 0)} />
    </label>
  );
}
