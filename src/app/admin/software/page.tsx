'use client';

import { useRef, useState } from 'react';
import Link from 'next/link';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, PageHead, Skeleton, useLoader, useToast } from '@/components/crm/ui';
import { readCsv, readXlsx, excelDate } from '@/components/crm/camps/disease/sheet';
import { useT } from '@/lib/i18n';
import { HmsLinkBox } from '@/components/crm/hms/HmsLinkBox';

interface SoftRes {
  choice?: string | null; onehms: boolean; canEdit: boolean;
  mocdoc: { ready: boolean; entityKey?: string | null; accessKeyId?: string | null; accessKeySaved: boolean; location?: string | null; lastSync?: string | null };
}
interface ArrivalResult { rows: number; matched: number; markedArrived: number; alreadyArrived: number; noLead: number }

const SYSTEMS = [
  { key: '1hms', name: '1HMS', how: 'NexEagle’s own; bookings go straight in' },
  { key: 'mocdoc', name: 'MocDoc', how: 'Live, with keys from MocDoc support' },
  { key: 'insta', name: 'Insta (Practo)', how: 'Upload the day’s appointment list' },
  { key: 'none', name: 'None or other', how: 'Mark who came by hand' },
];
const ROWS: [string, string, string, string][] = [
  ['Book a visit from NexMarket', 'Yes, as a request', 'Not yet', 'Not yet'],
  ['Who came (arrived)', 'Yes, every 10 minutes', 'Yes, each evening or when you press Bring in', 'From the list you upload'],
  ['ABHA sent with the booking', 'Not yet', 'Not yet', 'No'],
  ['Prescriptions and discharge letters on WhatsApp', 'Yes, with the link key', 'No', 'No'],
  ['Admission requests', 'Yes, with the link key', 'No', 'No'],
  ['OPD and IPD data for reports', 'Yes, what the 1HMS admin shares', 'No', 'No'],
];

/** Find the header row and the phone, name, date and status columns in an export from any hospital software. */
function readExport(sheet: string[][]) {
  const find = (row: string[], words: RegExp) => row.findIndex((c) => words.test((c ?? '').toLowerCase()));
  for (let h = 0; h < Math.min(10, sheet.length); h++) {
    const row = sheet[h] ?? [];
    const phone = find(row, /mobile|phone|contact|whatsapp/);
    if (phone < 0) continue;
    const name = find(row, /patient|name/);
    const date = find(row, /date|day|appt|appointment/);
    const status = find(row, /status|visit|check|arriv|came|state/);
    const rows = sheet.slice(h + 1).filter((r) => (r[phone] ?? '').trim()).map((r) => {
      const s = status >= 0 ? (r[status] ?? '').toLowerCase() : '';
      const came = status < 0 ? true : /check|arriv|came|seen|complete|visited|consult|done|yes/.test(s) && !/not|no.?show|cancel/.test(s);
      return { phone: (r[phone] ?? '').trim(), name: name >= 0 ? (r[name] ?? '').trim() : '', date: date >= 0 ? excelDate((r[date] ?? '').trim()) : '', came };
    });
    return { rows, hasStatus: status >= 0 };
  }
  return null;
}

/** Settings › Hospital software: 1HMS, MocDoc (keys pasted once) or Insta (upload the day's list), and who came. */
export default function SoftwarePage() {
  const { t } = useT();
  const [toast, showToast] = useToast();
  const { data, error, loading, reload, setData } = useLoader(() => crm.get<SoftRes>('/api/v1/software'), []);
  const [keys, setKeys] = useState({ entityKey: '', accessKeyId: '', accessKey: '', location: '' });
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState<string | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);

  const pick = async (choice: string) => {
    try { await crm.put('/api/v1/setup/software', { choice }); if (data) setData({ ...data, choice }); }
    catch (e) { showToast(friendlyError(e)); }
  };
  const saveKeys = async () => {
    setBusy(true);
    try {
      const r = await crm.put<{ doctors: { name: string }[] }>('/api/v1/software/mocdoc', keys);
      setKeys({ entityKey: '', accessKeyId: '', accessKey: '', location: '' });
      showToast(t('MocDoc answered: {n} doctors found.', { n: r.doctors.length })); await reload();
    } catch (e) { showToast(friendlyError(e)); await reload(); } finally { setBusy(false); }
  };
  const said = (r: ArrivalResult) => t('{rows} rows read · {marked} marked as came · {already} already marked · {none} with no matching lead', { rows: r.rows, marked: r.markedArrived, already: r.alreadyArrived, none: r.noLead });
  const sync = async () => {
    setBusy(true);
    try { const r = await crm.post<ArrivalResult>('/api/v1/software/mocdoc/sync', {}); setResult(said(r)); await reload(); }
    catch (e) { showToast(friendlyError(e)); } finally { setBusy(false); }
  };
  const upload = async (f?: File) => {
    if (!f) return;
    setResult(null);
    const name = f.name.toLowerCase();
    try {
      if (name.endsWith('.xls')) { showToast(t('Old .xls files can’t be read. Save it as .xlsx or .csv, then upload that.')); return; }
      const sheet = name.endsWith('.csv') || name.endsWith('.txt') ? readCsv(await f.text()) : await readXlsx(await f.arrayBuffer());
      const read = readExport(sheet);
      if (!read || read.rows.length === 0) { showToast(t('No phone or mobile column was found. The list needs the patient’s phone number.')); return; }
      setBusy(true);
      const r = await crm.post<ArrivalResult>('/api/v1/software/arrivals', { source: 'Insta', rows: read.rows });
      setResult(said(r) + (read.hasStatus ? '' : ` · ${t('No status column, so everyone on the list was counted as came.')}`));
    } catch (e) { showToast(friendlyError(e)); }
    finally { setBusy(false); if (fileRef.current) fileRef.current.value = ''; }
  };

  const m = data?.mocdoc;
  return (
    <main className="crm-page sw-page">
      {toast}
      <PageHead title={t('Your hospital software')} sub={t('Connect the system your front desk uses, so NexMarket knows who came and asks them how it went.')} />
      {error && <ErrorBox message={error} onRetry={reload} />}
      {loading && !data && <Skeleton h={300} />}
      {data && (
        <>
          <div className="sw-grid">
            {SYSTEMS.map((s) => (
              <button key={s.key} type="button" aria-pressed={data.choice === s.key} disabled={!data.canEdit} className={`sw-card${data.choice === s.key ? ' is-on' : ''}`} onClick={() => void pick(s.key)}>
                <strong>{s.name}</strong><small>{t(s.how)}</small>
                <span className="sw-state">{s.key === '1hms' ? (data.onehms ? t('Connected') : t('Not set up')) : s.key === 'mocdoc' ? (m?.ready ? t('Keys saved') : t('Not set up')) : s.key === 'insta' ? t('Excel only') : t('Always works')}</span>
              </button>
            ))}
          </div>

          {data.choice === '1hms' && (
            <section className="crm-card sw-box">
              <h2 className="crm-h2">1HMS</h2>
              <p>{data.onehms ? t('1HMS is connected: bookings go in as requests and NexMarket sees who came.') : t('Pick the doctor NexMarket books for in Leads › 1HMS appointments.')}</p>
              <Link className="crm-btn is-secondary" href="/admin/leads">{t('Open Leads')}</Link>
            </section>
          )}
          {data.choice === '1hms' && <HmsLinkBox toast={showToast} />}

          {data.choice === 'mocdoc' && (
            <section className="crm-card sw-box" aria-labelledby="sw-moc">
              <h2 id="sw-moc" className="crm-h2">{t('Connect MocDoc')}</h2>
              <ol className="sw-ol">
                <li>{t('Ask MocDoc support for API access for your hospital. They give an Access Key ID, an Access Key and your hospital’s Entity Key.')}</li>
                <li>{t('An admin pastes them here. The Access Key is kept encrypted and never shown again.')}</li>
                <li>{t('Save and check: NexMarket reads your doctors from MocDoc to make sure the keys work.')}</li>
              </ol>
              {m?.ready && <p className="sw-ok">{t('Keys saved: Entity Key {e}, Access Key ID {k}.', { e: m.entityKey ?? '', k: m.accessKeyId ?? '' })}{m.lastSync ? ` ${t('Last brought in {when}.', { when: new Date(m.lastSync).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' }) })}` : ''}</p>}
              {data.canEdit && (
                <div className="sw-keys">
                  <label className="crm-label">Entity Key<input className="crm-input" value={keys.entityKey} autoComplete="off" onChange={(e) => setKeys({ ...keys, entityKey: e.target.value })} placeholder={m?.entityKey ? t('Saved; type to change') : ''} /></label>
                  <label className="crm-label">Access Key ID<input className="crm-input" value={keys.accessKeyId} autoComplete="off" onChange={(e) => setKeys({ ...keys, accessKeyId: e.target.value })} placeholder={m?.accessKeyId ? t('Saved; type to change') : ''} /></label>
                  <label className="crm-label">Access Key<input className="crm-input" type="password" value={keys.accessKey} autoComplete="new-password" onChange={(e) => setKeys({ ...keys, accessKey: e.target.value })} placeholder={m?.accessKeySaved ? t('Saved; type to change') : ''} /></label>
                  <label className="crm-label">{t('Location (only if MocDoc gave one)')}<input className="crm-input" value={keys.location} onChange={(e) => setKeys({ ...keys, location: e.target.value })} placeholder={m?.location ?? ''} /></label>
                </div>
              )}
              <div className="sw-acts">
                {data.canEdit && <button type="button" className="crm-btn" disabled={busy} onClick={() => void saveKeys()}>{t('Save and check')}</button>}
                {m?.ready && <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => void sync()}>{t('Bring in today’s arrivals')}</button>}
              </div>
              <p className="crm-sub">{t('Each evening at about 6:30 pm NexMarket also brings in who came, before it asks them how the visit went.')}</p>
            </section>
          )}

          {data.choice === 'insta' && (
            <section className="crm-card sw-box" aria-labelledby="sw-insta">
              <h2 id="sw-insta" className="crm-h2">{t('Insta: upload the day’s appointment list')}</h2>
              <p>{t('Until Insta gives API access, export the appointment list from Insta each evening and upload it here. NexMarket matches people by phone and marks who came.')}</p>
              <p className="crm-sub">{t('The list needs a phone or mobile column. A date column and a status column (checked in, completed, no show) help; without a status, everyone on the list counts as came.')}</p>
              <input ref={fileRef} type="file" accept=".xlsx,.csv,.txt,.xls" className="crm-sr" onChange={(e) => void upload(e.target.files?.[0])} />
              <button type="button" className="crm-btn" disabled={busy} onClick={() => fileRef.current?.click()}>{busy ? t('Reading…') : t('Choose the Excel or CSV file')}</button>
            </section>
          )}

          {result && <div className="sw-result" role="status">{result}</div>}

          <section className="crm-card sw-box" aria-labelledby="sw-what">
            <h2 id="sw-what" className="crm-h2">{t('What moves between them')}</h2>
            <div className="crm-table-wrap">
              <table className="crm-table">
                <thead><tr><th scope="col">{t('What')}</th><th scope="col">1HMS</th><th scope="col">MocDoc</th><th scope="col">Insta</th></tr></thead>
                <tbody>{ROWS.map((r) => <tr key={r[0]}><th scope="row">{t(r[0])}</th><td>{t(r[1])}</td><td>{t(r[2])}</td><td>{t(r[3])}</td></tr>)}</tbody>
              </table>
            </div>
          </section>
        </>
      )}
    </main>
  );
}
