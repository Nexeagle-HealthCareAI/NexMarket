'use client';

import { useEffect, useState } from 'react';
import QRCode from 'qrcode';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, Modal, PageHead, Skeleton, useLoader, useToast } from '@/components/crm/ui';
import { useT } from '@/lib/i18n';

interface MyState { on: boolean; since?: string | null; backupLeft: number; required: boolean; policy: string; isAdmin: boolean }
interface PeopleRes { policy: string; total: number; on: number; people: { agentId: string; name: string; role: string; on: boolean; required: boolean }[] }

const POLICIES = [
  { key: 'admins', name: 'Admins only', sub: 'The minimum: anyone who can see every lead, change settings or export data' },
  { key: 'managers', name: 'Admins and managers', sub: 'Also marketing managers, who see money and approve spend' },
  { key: 'everyone', name: 'Everyone on the website', sub: 'Every person who signs in on the website (the field phone app is not included yet)' },
];

/** Settings › Security: my sign-in code (authenticator app and backup codes) and, for admins, who must use one. */
export default function SecurityPage() {
  const { t } = useT();
  const [toast, showToast] = useToast();
  const me = useLoader(() => crm.get<MyState>('/api/v1/security/me'), []);
  const [setupKey, setSetupKey] = useState<{ key: string; uri: string } | null>(null);
  const [qr, setQr] = useState('');
  const [code, setCode] = useState('');
  const [backup, setBackup] = useState<string[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [ask, setAsk] = useState<'off' | 'backup' | null>(null);
  const firstTime = typeof window !== 'undefined' && new URLSearchParams(window.location.search).get('setup') === '1';

  useEffect(() => {
    if (!setupKey) return;
    let alive = true;
    void QRCode.toDataURL(setupKey.uri, { margin: 1, width: 200 }).then((u) => { if (alive) setQr(u); }).catch(() => undefined);
    return () => { alive = false; };
  }, [setupKey]);

  const start = async () => {
    setBusy(true);
    try { setSetupKey(await crm.post<{ key: string; uri: string }>('/api/v1/security/mfa/start', {})); setCode(''); }
    catch (e) { showToast(friendlyError(e)); } finally { setBusy(false); }
  };
  const confirm = async () => {
    setBusy(true);
    try {
      const r = await crm.post<{ backupCodes: string[] }>('/api/v1/security/mfa/confirm', { code });
      setBackup(r.backupCodes); setSetupKey(null); setQr(''); setCode(''); await me.reload();
    } catch (e) { showToast(friendlyError(e)); } finally { setBusy(false); }
  };
  const withCode = async () => {
    setBusy(true);
    try {
      if (ask === 'backup') { const r = await crm.post<{ backupCodes: string[] }>('/api/v1/security/mfa/backup', { code }); setBackup(r.backupCodes); }
      else { await crm.post('/api/v1/security/mfa/off', { code }); showToast(t('Your sign-in code is off.')); }
      setAsk(null); setCode(''); await me.reload();
    } catch (e) { showToast(friendlyError(e)); } finally { setBusy(false); }
  };
  const download = () => {
    if (!backup) return;
    const blob = new Blob([`NexMarket backup codes\n\n${backup.join('\n')}\n\nEach code works once.\n`], { type: 'text/plain' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a'); a.href = url; a.download = 'nexmarket-backup-codes.txt'; a.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  };

  const d = me.data;
  return (
    <main className="crm-page sec-page">
      {toast}
      <PageHead title={t('Sign-in security')} sub={t('A 6-digit code from an app on your phone, as well as your password, so a stolen password alone can’t open patients’ data.')} />
      {me.error && <ErrorBox message={me.error} onRetry={me.reload} />}
      {me.loading && !d && <Skeleton h={260} />}
      {d && (
        <>
          {firstTime && !d.on && <div className="sec-must" role="status">{t('Your role must use a sign-in code. Set it up now: it takes about two minutes.')}</div>}

          <section className="crm-card sec-card" aria-labelledby="sec-mine">
            <h2 id="sec-mine" className="crm-h2">{t('Your sign-in code')}</h2>
            {d.on && !setupKey && (
              <>
                <p>{t('On since {date}. {n} backup codes left.', { date: d.since ? new Date(d.since).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' }) : '', n: d.backupLeft })}</p>
                <div className="sec-acts">
                  <button type="button" className="crm-btn is-secondary" onClick={() => { setAsk('backup'); setCode(''); }}>{t('Make new backup codes')}</button>
                  {!d.required && <button type="button" className="crm-btn is-secondary" onClick={() => { setAsk('off'); setCode(''); }}>{t('Turn off')}</button>}
                </div>
                {d.required && <p className="crm-sub">{t('Your role must use a sign-in code. New phone? Ask an admin to reset it, then set it up again.')}</p>}
              </>
            )}
            {!d.on && !setupKey && (
              <>
                <p>{t('Not set up yet.')} {d.required ? t('Your role must use one.') : t('Recommended for everyone who sees patients’ details.')}</p>
                <button type="button" className="crm-btn" disabled={busy} onClick={() => void start()}>{t('Set up my sign-in code')}</button>
              </>
            )}
            {setupKey && (
              <div className="sec-setup">
                <div className="sec-qr">{/* eslint-disable-next-line @next/next/no-img-element -- a QR code made in the browser as a data address */}
                  {qr ? <img src={qr} alt={t('QR code to scan with the authenticator app')} width={200} height={200} /> : <Skeleton h={200} w={200} />}</div>
                <div className="sec-steps">
                  <ol>
                    <li>{t('Install an authenticator app on your phone: Google Authenticator or Microsoft Authenticator.')}</li>
                    <li>{t('In the app, add an account and scan this picture.')}</li>
                    <li>{t('Type the 6-digit code it shows, to check it works.')}</li>
                  </ol>
                  <details>
                    <summary>{t('Can’t scan? Type this key instead')}</summary>
                    <code className="sec-key">{setupKey.key.replace(/(.{4})/g, '$1 ').trim()}</code>
                  </details>
                  <div className="sec-row">
                    <label className="crm-label">{t('Code from the app')}
                      <input className="crm-input sec-code" inputMode="numeric" autoComplete="one-time-code" maxLength={9} value={code} onChange={(e) => setCode(e.target.value)} />
                    </label>
                    <button type="button" className="crm-btn" disabled={busy || code.replace(/\D/g, '').length !== 6} onClick={() => void confirm()}>{t('Turn on')}</button>
                  </div>
                </div>
              </div>
            )}
          </section>

          {d.isAdmin && <PolicyCard toast={showToast} />}
        </>
      )}

      {backup && (
        <Modal title={t('Your backup codes')} onClose={() => setBackup(null)}
          actions={<><button type="button" className="crm-btn is-secondary" onClick={download}>{t('Download')}</button><button type="button" className="crm-btn" onClick={() => setBackup(null)}>{t('I’ve kept them safe')}</button></>}>
          <p>{t('Each code works once, when your phone isn’t with you. They are shown only now: print them or keep them somewhere safe.')}</p>
          <div className="sec-backup">{backup.map((c) => <code key={c}>{c}</code>)}</div>
        </Modal>
      )}
      {ask && (
        <Modal title={ask === 'off' ? t('Turn off your sign-in code?') : t('Make new backup codes?')} onClose={() => setAsk(null)}
          actions={<><button type="button" className="crm-btn is-secondary" onClick={() => setAsk(null)}>{t('Cancel')}</button><button type="button" className="crm-btn" disabled={busy || !code.trim()} onClick={() => void withCode()}>{ask === 'off' ? t('Turn off') : t('Make new codes')}</button></>}>
          <p>{ask === 'off' ? t('Type the code from your app to confirm.') : t('The old backup codes stop working. Type the code from your app to confirm.')}</p>
          <label className="crm-label">{t('Code from the app')}<input className="crm-input sec-code" inputMode="numeric" autoComplete="one-time-code" maxLength={9} value={code} onChange={(e) => setCode(e.target.value)} /></label>
        </Modal>
      )}
    </main>
  );
}

function PolicyCard({ toast }: { toast: (m: string) => void }) {
  const { t } = useT();
  const { data, setData } = useLoader(() => crm.get<PeopleRes>('/api/v1/security/people'), []);
  const [reset, setReset] = useState<{ agentId: string; name: string } | null>(null);
  if (!data) return <Skeleton h={200} />;
  const setPolicy = async (policy: string) => {
    try { setData(await crm.put<PeopleRes>('/api/v1/security/policy', { policy })); toast(t('Saved.')); }
    catch (e) { toast(friendlyError(e)); }
  };
  const doReset = async () => {
    if (!reset) return;
    try { await crm.post(`/api/v1/security/people/${encodeURIComponent(reset.agentId)}/reset`, {}); toast(t('{name} sets it up again at their next sign-in.', { name: reset.name })); setReset(null); setData(await crm.get<PeopleRes>('/api/v1/security/people')); }
    catch (e) { toast(friendlyError(e)); }
  };
  const missing = data.people.filter((p) => p.required && !p.on);
  return (
    <section className="crm-card sec-card" aria-labelledby="sec-rule">
      <h2 id="sec-rule" className="crm-h2">{t('Who must use a sign-in code')}</h2>
      <fieldset className="sec-policy">
        <legend className="crm-sub">{t('People who must use one are asked to set it up at their next sign-in.')}</legend>
        {POLICIES.map((p) => (
          <label key={p.key} className="sec-opt">
            <input type="radio" name="mfa-policy" checked={data.policy === p.key} onChange={() => void setPolicy(p.key)} />
            <span><strong>{t(p.name)}</strong><small className="crm-sub">{t(p.sub)}</small></span>
          </label>
        ))}
      </fieldset>
      <p>{t('{on} of {total} people have it on.', { on: data.on, total: data.total })} {missing.length > 0 && <span className="sec-warn">{t('{n} who must still haven’t set it up.', { n: missing.length })}</span>}</p>
      <div className="crm-table-wrap">
        <table className="crm-table">
          <thead><tr><th scope="col">{t('Person')}</th><th scope="col">{t('Sign-in code')}</th><th scope="col"><span className="crm-sr">{t('Actions')}</span></th></tr></thead>
          <tbody>
            {data.people.map((p) => (
              <tr key={p.agentId}>
                <td>{p.name}<br /><small className="crm-sub">{p.agentId}</small></td>
                <td>{p.on ? <span className="sec-chip is-on">{t('On')}</span> : p.required ? <span className="sec-chip is-warn">{t('Must set up')}</span> : <span className="sec-chip">{t('Off')}</span>}</td>
                <td>{p.on && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setReset({ agentId: p.agentId, name: p.name })}>{t('Reset (lost phone)')}</button>}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {reset && (
        <Modal title={t('Reset {name}’s sign-in code?', { name: reset.name })} onClose={() => setReset(null)}
          actions={<><button type="button" className="crm-btn is-secondary" onClick={() => setReset(null)}>{t('Cancel')}</button><button type="button" className="crm-btn" onClick={() => void doReset()}>{t('Reset')}</button></>}>
          <p>{t('Only do this when you are sure it is really them (call them first). They will set up a new code at their next sign-in.')}</p>
        </Modal>
      )}
    </section>
  );
}
