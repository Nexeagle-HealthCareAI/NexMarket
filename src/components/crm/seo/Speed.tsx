'use client';

import { useState } from 'react';
import { Gauge, KeyRound } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Pill, friendlyError, useLoader } from '@/components/crm/ui';
import { when } from './shared';

interface SpeedItem {
  path: string; score?: number | null; lcp?: number | null; cls?: number | null; tbt?: number | null;
  field?: string | null; fieldLcp?: number | null; fieldInp?: number | null; fieldCls?: number | null; fixes: string[]; error?: string | null;
}
interface SpeedData { at?: string | null; running: boolean; startedAt?: string | null; error?: string | null; items: SpeedItem[]; hasKey: boolean }

const FIELD: Record<string, ['ok' | 'warn' | 'bad', string]> = { FAST: ['ok', 'Fast'], AVERAGE: ['warn', 'Needs work'], SLOW: ['bad', 'Slow'] };
const secs = (ms?: number | null) => (ms == null ? '–' : `${(ms / 1000).toFixed(1)} s`);
const scoreClass = (n?: number | null) => (n == null ? '' : n >= 90 ? 'seo-p1' : n >= 50 ? 'seo-p2' : 'seo-bad-text');

/** Page speed on phones (Google PageSpeed Insights), checked every Monday or on demand. */
export function SeoSpeedCard({ editable, isAdmin, toast }: { editable: boolean; isAdmin: boolean; toast: (m: string) => void }) {
  const { data, reload } = useLoader(() => crm.get<SpeedData>('/api/v1/seo/speed'), []);
  const [busy, setBusy] = useState(false);
  const [key, setKey] = useState('');
  const [showKey, setShowKey] = useState(false);

  const check = async () => {
    setBusy(true);
    try { await crm.post('/api/v1/seo/speed/check'); toast('Speed check started. It takes a few minutes; press Refresh to see it.'); await reload(); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const saveKey = async () => {
    try { await crm.put('/api/v1/seo/speed/key', { key }); setKey(''); setShowKey(false); toast(key ? 'Key saved (stored encrypted).' : 'Key removed.'); await reload(); }
    catch (e) { toast(friendlyError(e)); }
  };

  if (!data) return null;
  return (
    <section className="crm-card ws-card" aria-label="Page speed on phones">
      <div className="ws-card-head">
        <h2 className="ws-h2"><Gauge size={17} aria-hidden /> Speed on phones <span className="crm-sub">{data.at ? `checked ${when(data.at)}` : 'not checked yet'}</span></h2>
        <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
          {data.running ? <span className="crm-sub">Checking… <button type="button" className="ws-link" onClick={() => void reload()}>Refresh</button></span>
            : editable && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void check()}>{busy ? 'Starting…' : 'Check page speed now'}</button>}
          {isAdmin && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setShowKey((v) => !v)}><KeyRound size={14} aria-hidden /> {data.hasKey ? 'PageSpeed key saved' : 'Add PageSpeed key'}</button>}
        </div>
      </div>
      {showKey && (
        <div className="seo-filters">
          <input className="crm-input" type="password" autoComplete="off" placeholder={data.hasKey ? 'Type a new key to replace it, or leave empty to remove it' : 'PageSpeed Insights key'} value={key} onChange={(e) => setKey(e.target.value)} aria-label="PageSpeed Insights key" />
          <button type="button" className="crm-btn is-sm" onClick={() => void saveKey()}>Save</button>
          <span className="crm-sub">Optional. Without a key Google allows only a few tests a day. The key is stored encrypted and never shown again.</span>
        </div>
      )}
      {data.error && <p className="ws-warn">{data.error}</p>}
      {data.items.length > 0 && (
        <div className="crm-table-wrap"><table className="crm-table">
          <thead><tr><th>Page</th><th>Score</th><th>Main content shown</th><th>Layout shift</th><th>Real visitors</th><th>Biggest fixes</th></tr></thead>
          <tbody>{data.items.map((i) => (
            <tr key={i.path}>
              <td>{i.path}</td>
              {i.error ? <td colSpan={5} className="crm-sub">{i.error}</td> : <>
                <td className="ws-num"><span className={scoreClass(i.score)}>{i.score ?? '–'}</span></td>
                <td className="ws-num">{secs(i.lcp)}</td>
                <td className="ws-num">{i.cls != null ? i.cls.toFixed(2) : '–'}</td>
                <td>{i.field && FIELD[i.field] ? <span title={`Real visitors: main content ${secs(i.fieldLcp)}, response to taps ${i.fieldInp ?? '–'} ms`}><Pill tone={FIELD[i.field][0]}>{FIELD[i.field][1]}</Pill></span> : <span className="crm-sub">not enough visitors</span>}</td>
                <td className="crm-sub seo-searches">{i.fixes.join(' · ') || '–'}</td>
              </>}
            </tr>
          ))}</tbody>
        </table></div>
      )}
      <p className="crm-sub" style={{ margin: 0 }}>Google&apos;s phone test, 90 or more is good and under 50 is slow. Main content should show within 2.5 s and layout shift stay under 0.1. Slow pages go on the Today list for the developer.</p>
    </section>
  );
}
