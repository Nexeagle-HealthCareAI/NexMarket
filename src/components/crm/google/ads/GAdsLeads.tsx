'use client';

import { useCallback, useEffect, useState } from 'react';
import { ArrowLeft, Copy, Eye, KeyRound } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Pill, Skeleton, friendlyError, useCopy } from '@/components/crm/ui';
import type { GMeta } from './types';

interface Setup {
  whatsapp: { codes: number; leads: number };
  web: { leads: number };
  leadForm: { url: string; hasKey: boolean; key?: string | null; last?: { receivedAt: string; isTest: boolean; error?: string | null } | null; leads: number };
  conversions: { arrived: boolean; admitted: boolean; sentAt?: string | null };
}
const dayIst = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit', timeZone: 'Asia/Kolkata' });

/** How a Google ad lead reaches the CRM, each way with whether it's working: WhatsApp codes, website form, lead forms, calls, results back to Google. */
export function GAdsLeads({ meta, toast, onBack, onMeta }: { meta: GMeta; toast: (m: string) => void; onBack: () => void; onMeta: () => void }) {
  const [s, setS] = useState<Setup | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [show, setShow] = useState(false);
  const [copyEl, copy] = useCopy(toast);
  const load = useCallback(async () => {
    try { setS(await crm.get<Setup>('/api/v1/google/ads/leads-setup')); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, []);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  if (error && !s) return <ErrorBox message={error} onRetry={load} />;
  if (!s) return <Skeleton h={500} />;
  const newKey = async () => {
    if (s.leadForm.hasKey && !window.confirm('Make a new key? Lead forms using the old key stop delivering until you paste the new one in Google Ads.')) return;
    try { await crm.post('/api/v1/google/ads/lead-key', {}); toast('New key made. Paste it in each lead form in Google Ads.'); await load(); onMeta(); } catch (e) { toast(friendlyError(e)); }
  };
  const last = s.leadForm.last;

  return (
    <div className="mad-page mad-narrow">
      <div className="mad-head">
        <button type="button" className="wa-link" onClick={onBack}><ArrowLeft size={15} aria-hidden /> Google Ads</button>
        <h2 className="crm-h1" style={{ margin: 0, fontSize: 24 }}>How Google ad leads reach the CRM</h2>
      </div>

      <section className="crm-card mad-sec">
        <div className="so-bar"><h2 className="crm-h2" style={{ margin: 0, flex: 1 }}>1. WhatsApp from the ad&apos;s page</h2>
          {s.whatsapp.codes > 0 ? <Pill tone="ok" dot>Working</Pill> : <Pill tone="warn" dot>Needs the website update</Pill>}</div>
        <ol className="gads-chain" aria-label="How a WhatsApp chat is credited">
          <li><strong>Ad click</strong>Google adds the click ID to the page address</li>
          <li><strong>Website page</strong>asks NexMarket for a short code for that click</li>
          <li><strong>WhatsApp button</strong>the message ends &ldquo;(Ref: GA-7K2M)&rdquo;</li>
          <li><strong>NexMarket</strong>finds the click, campaign and keyword behind the code</li>
          <li className="is-end"><strong>Lead &ldquo;Google ad&rdquo;</strong>when they come, Google is told</li>
        </ol>
        <span className="crm-sub">Last 30 days: {s.whatsapp.codes} ad visits got a code, {s.whatsapp.leads} of them wrote on WhatsApp. Codes are kept 90 days; nothing personal goes to Google.</span>
      </section>

      <div className="gads-two">
        <section className="crm-card mad-sec">
          <div className="so-bar"><h2 className="crm-h2" style={{ margin: 0, flex: 1 }}>2. Enquiry form on the website</h2><Pill tone="ok" dot>Working</Pill></div>
          <span className="crm-sub">The form sends the click ID and the campaign. {s.web.leads} lead{s.web.leads === 1 ? '' : 's'} from Google ads in the last 30 days.</span>
        </section>

        <section className="crm-card mad-sec">
          <div className="so-bar"><h2 className="crm-h2" style={{ margin: 0, flex: 1 }}>3. Lead-form ads</h2>
            {last && !last.isTest && !last.error ? <Pill tone="ok" dot>Working</Pill> : last?.isTest ? <Pill tone="ok" dot>Test received</Pill> : <Pill tone="neutral" dot>Not set up</Pill>}</div>
          <span className="crm-sub">Campaigns made here with the &ldquo;lead form&rdquo; goal are set up by themselves. For a form made in Google Ads: open it → Lead delivery → Webhook, paste these two, then press &ldquo;Send test data&rdquo;.</span>
          <div className="gads-copy"><code>{s.leadForm.url}</code><button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(s.leadForm.url, 'Address')}><Copy size={13} aria-hidden /> Copy</button></div>
          {meta.isAdmin && (
            <div className="gads-copy">
              <code>{s.leadForm.key ? (show ? s.leadForm.key : '•'.repeat(16)) : 'No key yet'}</code>
              {s.leadForm.key && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setShow((v) => !v)}><Eye size={13} aria-hidden /> {show ? 'Hide' : 'Show'}</button>}
              {s.leadForm.key && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(s.leadForm.key!, 'Key')}><Copy size={13} aria-hidden /> Copy</button>}
              <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void newKey()}><KeyRound size={13} aria-hidden /> {s.leadForm.hasKey ? 'New key' : 'Make the key'}</button>
            </div>
          )}
          <span className="crm-sub">
            {last ? `Last ${last.isTest ? 'test' : 'lead'}: ${dayIst.format(new Date(last.receivedAt))}${last.error ? ` (${last.error})` : ''}.` : 'Nothing received yet.'} {s.leadForm.leads} real lead{s.leadForm.leads === 1 ? '' : 's'} in 30 days. Test leads only prove the link; they never enter the inbox.
          </span>
        </section>

        <section className="crm-card mad-sec">
          <div className="so-bar"><h2 className="crm-h2" style={{ margin: 0, flex: 1 }}>4. Calls from ads</h2><Pill tone="ok" dot>Counted</Pill></div>
          <span className="crm-sub">Google counts calls per campaign but doesn&apos;t share the caller&apos;s number in India. When the desk logs a call and picks &ldquo;Google search&rdquo; under &ldquo;How did you hear?&rdquo;, the lead counts for Google.</span>
        </section>

        <section className="crm-card mad-sec">
          <div className="so-bar"><h2 className="crm-h2" style={{ margin: 0, flex: 1 }}>5. Telling Google who came</h2>
            {s.conversions.arrived && s.conversions.admitted ? <Pill tone="ok" dot>Ready</Pill> : <Pill tone="warn" dot>Set up in Setup</Pill>}</div>
          <span className="crm-sub">&ldquo;Came to hospital&rdquo; and &ldquo;Admitted&rdquo; go back to Google for every lead with an ad click, so Google learns which searches bring patients. Only the click ID and the time are sent.{s.conversions.sentAt ? ` Last sent ${dayIst.format(new Date(s.conversions.sentAt))}.` : ''}</span>
        </section>
      </div>
      {copyEl}
    </div>
  );
}
