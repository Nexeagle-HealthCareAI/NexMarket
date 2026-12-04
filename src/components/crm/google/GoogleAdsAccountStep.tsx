'use client';

import { useCallback, useEffect, useState, type ReactNode } from 'react';
import { AlertTriangle, CheckCircle2, ExternalLink, RefreshCw, XCircle } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError, Skeleton } from '@/components/crm/ui';

interface Campaign { id: string; name: string; status: string; serving?: string | null; primary?: string | null; reasons: (string | null)[]; channel?: string | null; start?: string | null; dailyBudget?: number | null }
interface ConvAction { id: string; name: string; type?: string | null; status?: string | null; category?: string | null; primary: boolean }
interface Status {
  ready: boolean; error?: string;
  account?: { id?: string; name?: string | null; currency?: string | null; timeZone?: string | null; status?: string | null; test: boolean; autoTagging: boolean; finalUrlSuffix?: string | null; suffixOk: boolean };
  billing?: 'approved' | 'pending' | 'missing' | 'unknown'; billingError?: string | null;
  campaigns?: Campaign[]; campaignsError?: string | null;
  conversionActions?: ConvAction[]; conversionsError?: string | null;
  convArrived?: string | null; convAdmitted?: string | null; billingUrl?: string;
}

/** Google's status words, in plain English. */
const WORDS: Record<string, string> = {
  ENABLED: 'On', PAUSED: 'Paused', REMOVED: 'Removed', ELIGIBLE: 'Running', SERVING: 'Running', PENDING: 'Waiting to start', ENDED: 'Ended',
  SUSPENDED: 'Suspended', NOT_ELIGIBLE: 'Not running', LIMITED: 'Running, limited', LEARNING: 'Learning', MISCONFIGURED: 'Set up wrong',
  SEARCH: 'Search', VIDEO: 'YouTube', DISPLAY: 'Display', PERFORMANCE_MAX: 'Performance Max', DEMAND_GEN: 'Demand Gen',
  QUALIFIED_LEAD: 'Qualified lead', CONVERTED_LEAD: 'Converted lead', UPLOAD_CLICKS: 'From clicks (NexMarket)',
};
const REASONS: Record<string, string> = {
  CAMPAIGN_PAUSED: 'paused', CAMPAIGN_PENDING: 'waiting to start', CAMPAIGN_ENDED: 'ended', CAMPAIGN_DRAFT: 'draft',
  BIDDING_STRATEGY_LEARNING: 'bidding is learning', BUDGET_CONSTRAINED: 'held back by its daily budget', HAS_ADS_DISAPPROVED: 'an ad was disapproved',
  HAS_ADS_LIMITED_BY_POLICY: 'an ad is limited by policy', MOST_ADS_UNDER_REVIEW: 'ads are being reviewed', MISSING_INVOICE_SETUP: 'no payment set up',
  ACCOUNT_NOT_ACTIVE: 'the account is not active yet', NO_ACTIVE_ADS: 'no ads switched on', NO_ACTIVE_KEYWORDS: 'no keywords switched on',
};
const w = (s?: string | null) => (s ? WORDS[s] ?? s.toLowerCase().replace(/_/g, ' ') : '');
const money = (n: number | null | undefined, cur?: string | null) => (n == null ? '' : `${cur === 'INR' || !cur ? '₹' : `${cur} `}${n.toLocaleString('en-IN')}`);

function Row({ ok, warn, title, children }: { ok: boolean; warn?: boolean; title: string; children: ReactNode }) {
  return (
    <li className={ok ? 'is-ok' : warn ? 'is-warn' : 'is-bad'}>
      {ok ? <CheckCircle2 size={15} aria-hidden /> : warn ? <AlertTriangle size={15} aria-hidden /> : <XCircle size={15} aria-hidden />}
      <span className="gga-row"><strong>{title}</strong>{children}</span>
    </li>
  );
}

/**
 * Google → Setup, step 5: the Google Ads account as Google reports it. Shows whether payment is in place, turns on the
 * tracking that lets enquiries be matched to campaigns, makes the two conversion goals NexMarket sends patients to, and
 * lists the campaigns with what is stopping each one.
 */
export function GoogleAdsAccountStep({ connected, adsPicked, toast, onConversions }: { connected: boolean; adsPicked: boolean; toast: (m: string) => void; onConversions: () => void }) {
  const [s, setS] = useState<Status | null>(null);
  const [busy, setBusy] = useState<'' | 'load' | 'tracking' | 'conv'>('');

  const load = useCallback(async () => {
    setBusy('load');
    try { setS(await crm.get<Status>('/api/v1/settings/google/ads')); } catch (e) { toast(friendlyError(e)); } finally { setBusy(''); }
  }, [toast]);
  useEffect(() => { if (!connected || !adsPicked) return; const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [connected, adsPicked, load]);

  const tracking = async () => {
    setBusy('tracking');
    try { setS(await crm.post<Status>('/api/v1/settings/google/ads/tracking')); toast('Tracking is on: ads now carry a click code and the campaign name.'); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(''); }
  };
  const conversions = async () => {
    setBusy('conv');
    try {
      const r = await crm.post<{ arrived?: string; admitted?: string; created: number }>('/api/v1/settings/google/ads/conversions');
      toast(r.created ? `Made ${r.created} conversion ${r.created === 1 ? 'goal' : 'goals'} in Google Ads and saved them below.` : 'The conversion goals were already there; their IDs are saved below.');
      onConversions();
      await load();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(''); }
  };

  const a = s?.account;
  const ours = (s?.conversionActions ?? []).filter((c) => c.id === s?.convArrived || c.id === s?.convAdmitted);
  const allDone = s?.ready && s.billing === 'approved' && a?.autoTagging && a.suffixOk && !!s.convArrived;

  return (
    <section className="crm-card so-card">
      <div className="gga-head">
        <h2 className="crm-h2 gg-step" style={{ margin: 0 }}><span className={`gg-n${allDone ? ' is-done' : ''}`}>{allDone ? <CheckCircle2 size={16} aria-hidden /> : 5}</span> The Google Ads account</h2>
        {s?.ready && <button type="button" className="crm-btn is-secondary is-sm" disabled={!!busy} onClick={() => void load()}><RefreshCw size={14} aria-hidden /> {busy === 'load' ? 'Checking…' : 'Check again'}</button>}
      </div>
      <p className="crm-sub" style={{ margin: 0 }}>What Google Ads says about the account NexMarket is linked to: whether ads can run, whether they can be matched to enquiries, and each campaign&apos;s state.</p>
      {!connected ? <p className="crm-sub" style={{ margin: 0 }}>Sign in first.</p> : !adsPicked ? <p className="crm-sub" style={{ margin: 0 }}>Pick the Google Ads account in step 3 first.</p> : !s ? <Skeleton h={180} /> : !s.ready ? (
        <p className="gg-err" style={{ margin: 0 }}><XCircle size={13} aria-hidden /> {s.error}</p>
      ) : (
        <>
          <span className="crm-sub">{a?.name ?? 'Account'} · {a?.id?.replace(/(\d{3})(\d{3})(\d{4})/, '$1-$2-$3')} · {a?.currency} · {a?.timeZone}{a?.test ? ' · test account' : ''}</span>
          <ul className="gg-runs gga-list">
            <Row ok={s.billing === 'approved'} warn={s.billing === 'pending' || s.billing === 'unknown'} title="Payment">
              <span className="crm-sub">
                {s.billing === 'approved' ? 'Set up. Ads can run.'
                  : s.billing === 'pending' ? 'Added, and Google is still checking it. Ads start once it is approved.'
                  : s.billing === 'unknown' ? `NexMarket couldn't read the billing status${s.billingError ? ` (${s.billingError})` : ''}. Check it in Google Ads.`
                  : 'Not set up yet, so no ad can run. Only the account owner can add a card or UPI, in Google Ads.'}
              </span>
              {s.billing !== 'approved' && s.billingUrl && <a className="wa-link" href={s.billingUrl} target="_blank" rel="noreferrer">Open billing in Google Ads <ExternalLink size={12} aria-hidden /></a>}
            </Row>
            <Row ok={!!a?.autoTagging && !!a?.suffixOk} title="Tracking">
              <span className="crm-sub">
                {a?.autoTagging ? 'Auto-tagging is on' : 'Auto-tagging is off'}{' · '}
                {a?.suffixOk ? 'campaign tags are added to every ad link' : 'ad links carry no campaign tags'}.
                {!(a?.autoTagging && a?.suffixOk) && ' Without both, a website enquiry cannot be matched to the ad or campaign it came from.'}
              </span>
              {!(a?.autoTagging && a?.suffixOk) && <button type="button" className="crm-btn is-sm" disabled={!!busy} onClick={() => void tracking()}>{busy === 'tracking' ? 'Turning on…' : 'Turn tracking on'}</button>}
            </Row>
            <Row ok={!!s.convArrived} title="Conversion goals">
              <span className="crm-sub">
                {s.convArrived
                  ? `${ours.map((c) => `“${c.name}”`).join(' and ') || 'Saved'}: patients from ads who come to the hospital${s.convAdmitted ? ' or are admitted' : ''} are sent to Google Ads each morning (step 6).`
                  : 'None yet. NexMarket can make “Came to hospital” and “Admitted” in Google Ads and save them in step 6.'}
              </span>
              {(!s.convArrived || !s.convAdmitted) && <button type="button" className="crm-btn is-sm" disabled={!!busy} onClick={() => void conversions()}>{busy === 'conv' ? 'Making them…' : s.convArrived ? 'Add “Admitted” too' : 'Make both for me'}</button>}
              {s.conversionsError && <span className="gg-err">{s.conversionsError}</span>}
            </Row>
          </ul>

          <h3 className="gga-h">Campaigns</h3>
          {s.campaignsError ? <p className="gg-err" style={{ margin: 0 }}>{s.campaignsError}</p>
            : !(s.campaigns ?? []).length ? (
              <p className="crm-sub" style={{ margin: 0 }}>
                No campaign has been published yet. A campaign started in Google Ads stays a draft there until payment is set up and it is published, and drafts don&apos;t show here.
              </p>
            ) : (
              <div className="crm-table-wrap">
                <table className="crm-table">
                  <thead><tr><th scope="col">Campaign</th><th scope="col">Type</th><th scope="col">State</th><th scope="col">Daily budget</th></tr></thead>
                  <tbody>
                    {(s.campaigns ?? []).map((c) => (
                      <tr key={c.id}>
                        <td><strong>{c.name}</strong>{c.start && <span className="crm-cell-sub" style={{ display: 'block' }}>From {c.start}</span>}</td>
                        <td>{w(c.channel)}</td>
                        <td>
                          {w(c.status === 'ENABLED' ? c.primary ?? c.serving : c.status)}
                          {c.reasons.filter(Boolean).length > 0 && <span className="crm-cell-sub" style={{ display: 'block' }}>{c.reasons.filter(Boolean).map((r) => REASONS[r!] ?? w(r)).join(', ')}</span>}
                        </td>
                        <td>{money(c.dailyBudget, a?.currency)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
        </>
      )}
    </section>
  );
}
