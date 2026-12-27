'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError, Modal, Pill, Skeleton, useLoader } from '@/components/crm/ui';
import { useT } from '@/lib/i18n';

export interface HmsLinkStatus {
  connected: boolean; state?: string | null; hospital?: string | null; error?: string | null;
  permissions: { key: string; label: string }[]; doctors: { id: string; name?: string | null }[];
  lastSync?: string | null; visits: number; admissions: number; canEdit: boolean;
}
interface SyncRes { visits: number; admissions: number; requests: number; arrived: number; admitted: number; error?: string | null }

const ALL = ['book_opd', 'request_admission', 'prescriptions', 'discharge', 'opd_records', 'ipd_records'];
const LABEL: Record<string, string> = {
  book_opd: 'Book OPD', request_admission: 'Request admissions', prescriptions: 'Prescriptions',
  discharge: 'Discharge letters', opd_records: 'OPD records', ipd_records: 'IPD records',
};
const when = (iso?: string | null) => iso ? new Date(iso).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' }) : '';

/**
 * Settings › Hospital software › 1HMS: paste the key a 1HMS admin made in 1HMS › Settings › Connected apps. NexMarket checks
 * it with 1HMS, keeps it encrypted, and shows what 1HMS allows. Permissions are changed in 1HMS, never here.
 */
export function HmsLinkBox({ toast }: { toast: (m: string) => void }) {
  const { t } = useT();
  const { data, loading, reload, setData } = useLoader(() => crm.get<HmsLinkStatus>('/api/v1/hms-link'), []);
  const [key, setKey] = useState('');
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<string | null>(null);
  const [leaving, setLeaving] = useState(false);
  const [removeData, setRemoveData] = useState(false);

  const connect = async () => {
    setBusy(true); setSaid(null);
    try { setData(await crm.put<HmsLinkStatus>('/api/v1/hms-link/key', { key })); setKey(''); toast(t('1HMS accepted the key.')); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const sync = async () => {
    setBusy(true); setSaid(null);
    try {
      const r = await crm.post<SyncRes>('/api/v1/hms-link/sync', {});
      setSaid(t('{v} OPD visits and {a} admissions brought in · {arr} leads marked came · {adm} marked admitted', { v: r.visits, a: r.admissions, arr: r.arrived, adm: r.admitted }) + (r.error ? ` · ${r.error}` : ''));
      await reload();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const disconnect = async () => {
    setBusy(true);
    try { setData(await crm.post<HmsLinkStatus>('/api/v1/hms-link/disconnect', { removeData })); setLeaving(false); toast(t('1HMS disconnected.')); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  if (loading && !data) return <Skeleton h={160} />;
  if (!data) return null;
  const allowed = new Set(data.permissions.map((p) => p.key));
  const paused = data.state === 'paused';
  const revoked = data.state === 'revoked';

  return (
    <section className="crm-card sw-box" aria-labelledby="sw-link">
      <h2 id="sw-link" className="crm-h2">{t('Link to 1HMS')}</h2>
      {!data.connected ? (
        <>
          <ol className="sw-ol">
            <li>{t('In 1HMS, an admin opens Settings › Connected apps and presses Connect NexMarket.')}</li>
            <li>{t('They tick what NexMarket may do and press Create key. 1HMS shows the key once.')}</li>
            <li>{t('Paste it here. NexMarket checks it with 1HMS and keeps it encrypted.')}</li>
          </ol>
          {data.canEdit ? (
            <div className="sw-acts hl-key">
              <label className="crm-label hl-key-field">{t('1HMS key')}
                <input className="crm-input" type="password" autoComplete="off" spellCheck={false} value={key} onChange={(e) => setKey(e.target.value)} placeholder="hms_link_…" />
              </label>
              <button type="button" className="crm-btn" disabled={busy || key.trim().length < 20} onClick={() => void connect()}>{busy ? t('Checking…') : t('Connect')}</button>
            </div>
          ) : <p className="crm-sub">{t('Only an admin can connect 1HMS.')}</p>}
        </>
      ) : (
        <>
          <p className={revoked || paused ? 'hl-warn' : 'sw-ok'}>
            {revoked ? t('1HMS no longer accepts this key. Ask the 1HMS admin for a new one and paste it here.')
              : paused ? t('Paused by 1HMS. Nothing moves until the 1HMS admin turns it back on.')
              : t('Connected to {h}.', { h: data.hospital ?? '1HMS' })}
          </p>
          <div>
            <p className="crm-sub hl-label">{t('What 1HMS allows')}</p>
            <ul className="hl-perms" aria-label={t('What 1HMS allows')}>
              {ALL.map((k) => <li key={k}><Pill tone={allowed.has(k) ? 'ok' : 'neutral'}>{allowed.has(k) ? '✓ ' : ''}{t(LABEL[k])}</Pill></li>)}
            </ul>
            <p className="crm-sub">{t('To change these, the 1HMS admin edits the permissions in 1HMS.')}</p>
          </div>
          {data.doctors.length > 0 && <p className="crm-sub">{t('Doctors')}: {data.doctors.map((d) => d.name ?? d.id).join(', ')}</p>}
          <p className="crm-sub">
            {data.lastSync ? t('Last sync {when}', { when: when(data.lastSync) }) : t('Not synced yet')} · {t('{v} OPD visits, {a} admissions', { v: data.visits, a: data.admissions })}
            {data.error ? ` · ${data.error}` : ''}
          </p>
          <div className="sw-acts">
            <button type="button" className="crm-btn" disabled={busy || revoked || paused} onClick={() => void sync()}>{busy ? t('Syncing…') : t('Sync now')}</button>
            {data.canEdit && <button type="button" className="crm-btn is-danger" disabled={busy} onClick={() => setLeaving(true)}>{t('Disconnect')}</button>}
          </div>
          {revoked && data.canEdit && (
            <div className="sw-acts hl-key">
              <label className="crm-label hl-key-field">{t('New 1HMS key')}
                <input className="crm-input" type="password" autoComplete="off" spellCheck={false} value={key} onChange={(e) => setKey(e.target.value)} placeholder="hms_link_…" />
              </label>
              <button type="button" className="crm-btn" disabled={busy || key.trim().length < 20} onClick={() => void connect()}>{t('Connect')}</button>
            </div>
          )}
          {said && <p className="sw-result" role="status">{said}</p>}
        </>
      )}
      {leaving && (
        <Modal title={t('Disconnect 1HMS?')} onClose={() => setLeaving(false)} actions={<>
          <button type="button" className="crm-btn is-secondary" onClick={() => setLeaving(false)}>{t('Keep it')}</button>
          <button type="button" className="crm-btn is-danger" disabled={busy} onClick={() => void disconnect()}>{t('Disconnect')}</button>
        </>}>
          <p>{t('NexMarket forgets the key and stops syncing. The 1HMS admin can also revoke it in 1HMS.')}</p>
          <label className="hl-check"><input type="checkbox" checked={removeData} onChange={(e) => setRemoveData(e.target.checked)} /> {t('Also remove the {v} OPD visits and {a} admissions brought in from 1HMS', { v: data.visits, a: data.admissions })}</label>
        </Modal>
      )}
    </section>
  );
}
