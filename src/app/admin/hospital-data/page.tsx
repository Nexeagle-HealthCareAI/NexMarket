'use client';

import { useState } from 'react';
import Link from 'next/link';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, PageHead, rupees, Skeleton, useLoader } from '@/components/crm/ui';
import { useT } from '@/lib/i18n';

interface Report {
  from: string; to: string;
  totals: { opd: number; opdBooked: number; patients: number; ipd: number; ipdBill: number; opdPaid: number; withPhone: number; consented: number };
  months: { month: string; label: string; opd: number; newPatients: number; ipd: number; ipdBill: number; opdPaid: number }[];
  areas: { area: string; district?: string | null; opd: number; ipd: number }[];
  doctors: { doctor: string; opd: number; ipd: number }[];
  problems: { problem: string; opd: number; ipd: number }[];
  sources: { source: string; opd: number }[];
  ipdSources: { source: string; ipd: number }[];
  funnel: { source: string; leads: number; opd: number; ipd: number }[];
  partners: { partner: string; leads: number; opd: number; ipd: number }[];
}
interface Link1 { connected: boolean; permissions: { key: string }[]; lastSync?: string | null }

const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
const pct = (a: number, b: number) => (b > 0 ? `${Math.round((a * 100) / b)}%` : '–');

/** One table with a bar beside each count, so the biggest rows stand out without a chart library. */
function Table({ caption, head, rows, max }: { caption: string; head: string[]; rows: (string | number)[][]; max: number }) {
  return (
    <div className="crm-table-wrap">
      <table className="crm-table hd-table">
        <caption className="crm-sr">{caption}</caption>
        <thead><tr>{head.map((h, i) => <th key={h} scope="col" className={i > 0 ? 'num' : undefined}>{h}</th>)}</tr></thead>
        <tbody>
          {rows.map((r, i) => (
            <tr key={i}>
              <th scope="row">{r[0]}</th>
              {r.slice(1).map((c, j) => (
                <td key={j} className="num">
                  {j === 0 && typeof c === 'number' && max > 0 && <span className="hd-bar" style={{ width: `${Math.max(2, (c * 100) / max)}%` }} aria-hidden />}
                  <span className="hd-n">{c}</span>
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

/** Leads › Hospital data: OPD and IPD from 1HMS for marketing decisions. Only roles with "Hospital data" see it. */
export default function HospitalDataPage() {
  const { t } = useT();
  const now = new Date();
  const [from, setFrom] = useState(iso(new Date(now.getFullYear(), now.getMonth() - 5, 1)));
  const [to, setTo] = useState(iso(now));
  const link = useLoader(() => crm.get<Link1>('/api/v1/hms-link'), []);
  const { data, error, loading, reload } = useLoader(() => crm.get<Report>(`/api/v1/hms-link/report?from=${from}&to=${to}`), [from, to]);

  const noRecords = link.data && (!link.data.connected || !link.data.permissions.some((p) => p.key === 'opd_records' || p.key === 'ipd_records'));
  const tot = data?.totals;
  const mOpd = Math.max(0, ...(data?.months ?? []).map((m) => m.opd));
  return (
    <main className="crm-page hd-page">
      <PageHead title={t('Hospital data')} sub={t('OPD and IPD from 1HMS, to see where patients come from and what brings them. Only what the 1HMS admin shares is here.')} />
      {noRecords && (
        <section className="crm-card sw-box">
          <p>{link.data?.connected ? t('1HMS hasn’t shared OPD or IPD records with NexMarket. The 1HMS admin can tick them in 1HMS › Settings › Connected apps.') : t('1HMS isn’t connected yet.')}</p>
          <Link className="crm-btn is-secondary" href="/admin/software">{t('Open Hospital software')}</Link>
        </section>
      )}
      <div className="hd-range">
        <label className="crm-field">{t('From')}<input className="crm-input" type="date" value={from} max={to} onChange={(e) => setFrom(e.target.value)} /></label>
        <label className="crm-field">{t('To')}<input className="crm-input" type="date" value={to} min={from} onChange={(e) => setTo(e.target.value)} /></label>
      </div>
      {error && <ErrorBox message={error} onRetry={reload} />}
      {loading && !data && <Skeleton h={300} />}
      {data && tot && (
        tot.opdBooked + tot.ipd === 0 ? <Empty title={t('No visits or admissions in these dates')}>{t('Records arrive every 15 minutes once 1HMS is connected.')}</Empty> : (
          <>
            <div className="hd-tiles" role="list">
              <div className="crm-card hd-tile" role="listitem"><span>{t('OPD visits')}</span><strong>{tot.opd}</strong><small>{t('{n} patients', { n: tot.patients })}</small></div>
              <div className="crm-card hd-tile" role="listitem"><span>{t('Admissions')}</span><strong>{tot.ipd}</strong><small>{t('{p} of OPD patients', { p: pct(tot.ipd, tot.patients) })}</small></div>
              <div className="crm-card hd-tile" role="listitem"><span>{t('IPD bills')}</span><strong>{rupees(tot.ipdBill)}</strong><small>{t('OPD paid {r}', { r: rupees(tot.opdPaid) })}</small></div>
              <div className="crm-card hd-tile" role="listitem"><span>{t('Agreed to messages')}</span><strong>{tot.consented}</strong><small>{t('of {n} with a phone', { n: tot.withPhone })}</small></div>
            </div>

            <section className="crm-card hd-box"><h2 className="crm-h2">{t('By month')}</h2>
              <Table caption={t('By month')} head={[t('Month'), 'OPD', t('New patients'), 'IPD', t('IPD bills')]} max={mOpd}
                rows={data.months.map((m) => [m.label, m.opd, m.newPatients, m.ipd, rupees(m.ipdBill)])} />
            </section>
            <section className="crm-card hd-box"><h2 className="crm-h2">{t('Where patients come from')}</h2>
              <Table caption={t('By area')} head={[t('Block or town'), 'OPD', 'IPD', t('District')]} max={Math.max(0, ...data.areas.map((a) => a.opd))}
                rows={data.areas.map((a) => [a.area, a.opd, a.ipd, a.district ?? ''])} />
            </section>
            <section className="crm-card hd-box"><h2 className="crm-h2">{t('Leads that came, by source')}</h2>
              <p className="crm-sub">{t('Leads made in these dates, and how many came to OPD and were admitted.')}</p>
              <Table caption={t('Leads by source')} head={[t('Source'), t('Leads'), 'OPD', 'IPD', t('Came')]} max={Math.max(0, ...data.funnel.map((f) => f.leads))}
                rows={data.funnel.map((f) => [t(f.source), f.leads, f.opd, f.ipd, pct(f.opd, f.leads)])} />
            </section>
            <section className="crm-card hd-box"><h2 className="crm-h2">{t('How OPD patients booked')}</h2>
              <Table caption={t('OPD by source')} head={[t('Source'), 'OPD']} max={Math.max(0, ...data.sources.map((s) => s.opd))} rows={data.sources.map((s) => [s.source, s.opd])} />
              {data.ipdSources.length > 0 && <Table caption={t('IPD by referral')} head={[t('Referral'), 'IPD']} max={Math.max(0, ...data.ipdSources.map((s) => s.ipd))} rows={data.ipdSources.map((s) => [s.source, s.ipd])} />}
            </section>
            <section className="crm-card hd-box"><h2 className="crm-h2">{t('Problems')}</h2>
              <Table caption={t('By problem')} head={[t('Problem'), 'OPD', 'IPD']} max={Math.max(0, ...data.problems.map((p) => p.opd))} rows={data.problems.map((p) => [p.problem, p.opd, p.ipd])} />
            </section>
            <section className="crm-card hd-box"><h2 className="crm-h2">{t('Doctors')}</h2>
              <Table caption={t('By doctor')} head={[t('Doctor'), 'OPD', 'IPD']} max={Math.max(0, ...data.doctors.map((d) => d.opd))} rows={data.doctors.map((d) => [d.doctor, d.opd, d.ipd])} />
            </section>
            {data.partners.length > 0 && (
              <section className="crm-card hd-box"><h2 className="crm-h2">{t('Partners whose patients came')}</h2>
                <Table caption={t('Partners')} head={[t('Partner'), t('Leads'), 'OPD', 'IPD']} max={Math.max(0, ...data.partners.map((p) => p.leads))}
                  rows={data.partners.map((p) => [p.partner, p.leads, p.opd, p.ipd])} />
              </section>
            )}
          </>
        )
      )}
    </main>
  );
}
