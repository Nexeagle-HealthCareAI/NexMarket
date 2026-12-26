'use client';

import Link from 'next/link';
import { ArrowRight, CircleCheck, Clock, IndianRupee, MessageCircle, PhoneCall } from 'lucide-react';
import type { ComponentType } from 'react';
import { AREA_LABEL, LEAK_LINK, day, pct, rupees, type DayStat, type Scorecard } from './shared';

/** A small line of the last days' values; a gap where a day has none. */
function Spark({ values: all, tone = 'accent' }: { values: (number | null)[]; tone?: 'accent' | 'ok' | 'bad' }) {
  const first = all.findIndex((x) => x != null);
  const values = first < 0 ? [] : all.slice(first);
  const v = values.filter((x): x is number => x != null);
  if (v.length < 3) return <span className="im-spark-empty">trend after a few nights</span>;
  const max = Math.max(...v, 1), min = Math.min(...v, 0), w = 96, h = 26;
  const pts = values.map((x, i) => (x == null ? null : `${(i * w) / (values.length - 1)},${h - 2 - ((x - min) / (max - min || 1)) * (h - 4)}`)).filter(Boolean).join(' ');
  return <svg className={`im-spark tone-${tone}`} viewBox={`0 0 ${w} ${h}`} width={w} height={h} aria-hidden="true"><polyline points={pts} /></svg>;
}

function Change({ now, before, lowerIsBetter, unit = '' }: { now: number | null; before: number | null; lowerIsBetter?: boolean; unit?: string }) {
  if (now == null || before == null) return null;
  if (now === before) return <span className="im-chg">same as before</span>;
  const better = lowerIsBetter ? now < before : now > before;
  return <span className={`im-chg ${better ? 'is-good' : 'is-bad'}`}>{now > before ? '▲' : '▼'} {Math.abs(Math.round((now - before) * 10) / 10)}{unit} vs before</span>;
}

/** Leads → replied → booked → came → admitted, as bars sized against leads, with the step-to-step rate. */
function Funnel({ data }: { data: Scorecard }) {
  const { now, before } = data;
  const steps = [
    { key: 'leads', label: 'New leads', n: now.leads, b: before.leads, of: null as number | null },
    { key: 'replied', label: 'Got a reply', n: now.replied, b: before.replied, of: now.leads },
    { key: 'booked', label: 'Booked', n: now.booked, b: before.booked, of: now.replied },
    { key: 'arrived', label: 'Came', n: now.arrived, b: before.arrived, of: now.booked },
    { key: 'admitted', label: 'Admitted', n: now.admitted, b: before.admitted, of: now.arrived },
  ];
  const top = Math.max(now.leads, 1);
  return (
    <section className="crm-card im-card" aria-labelledby="im-funnel">
      <div className="im-card-head"><h2 id="im-funnel" className="im-h2">From lead to patient</h2><span className="crm-sub">{day(now.from)} – {day(now.to)}</span></div>
      <ol className="im-funnel">
        {steps.map((s, i) => {
          const rate = s.of != null ? pct(s.n, s.of) : null;
          return (
            <li key={s.key} className={`im-step step-${i}`}>
              <div className="im-step-label">{s.label}</div>
              <div className="im-bar-track"><div className="im-bar" style={{ width: `${Math.max(2, (100 * s.n) / top)}%` }} /></div>
              <div className="im-step-n"><strong>{s.n}</strong><Change now={s.n} before={s.b} /></div>
              <div className="im-step-rate">{rate != null ? <><strong>{rate}%</strong> of the step before</> : ''}</div>
            </li>
          );
        })}
      </ol>
      <p className="crm-sub im-foot">Booked, came and admitted are each lead&apos;s status today, so the latest days keep filling in.</p>
    </section>
  );
}

function Tile({ icon: Icon, label, value, sub, spark, tone = 'neutral' }: { icon: ComponentType<{ size?: number }>; label: string; value: string; sub?: React.ReactNode; spark?: React.ReactNode; tone?: 'neutral' | 'bad' | 'warn' | 'ok' }) {
  return (
    <div className={`im-tile tone-${tone}`}>
      <div className="im-tile-top"><span className="im-tile-ic" aria-hidden="true"><Icon size={16} /></span>{label}</div>
      <div className="im-tile-v">{value}</div>
      {sub && <div className="im-tile-sub">{sub}</div>}
      {spark}
    </div>
  );
}

export function TodayView({ data, history }: { data: Scorecard; history: DayStat[] }) {
  const { now, before, callbacks: cb, spend } = data;
  const last = history.slice(-21);
  const top = data.leaks.slice(0, 3), rest = data.leaks.slice(3);
  const reply = now.medianReplyMinutes;
  return (
    <div className="im-today">
      <section className="im-fix" aria-labelledby="im-fix">
        <h2 id="im-fix" className="im-h2">Fix first</h2>
        {top.length === 0 ? (
          <div className="crm-card im-allgood"><CircleCheck size={20} aria-hidden="true" /> Nothing stands out in these days.</div>
        ) : (
          <div className="im-leaks">
            {top.map((l, i) => {
              const link = LEAK_LINK[l.area];
              return (
                <article key={i} className={`crm-card im-leak sev-${l.weight >= 75 ? 'high' : l.weight >= 55 ? 'mid' : 'low'}`}>
                  <div className="im-leak-area">{i + 1}. {AREA_LABEL[l.area] ?? l.area}</div>
                  <p className="im-leak-text">{l.text}</p>
                  {link && <Link href={link.href} className="im-leak-go">{link.label} <ArrowRight size={14} aria-hidden="true" /></Link>}
                </article>
              );
            })}
          </div>
        )}
        {rest.length > 0 && (
          <details className="im-more"><summary>{rest.length} more</summary>
            <ul>{rest.map((l, i) => <li key={i}><span className="im-more-area">{AREA_LABEL[l.area] ?? l.area}</span> {l.text}</li>)}</ul>
          </details>
        )}
      </section>

      <div className="im-tiles">
        <Tile icon={Clock} label="First reply (median)" value={reply != null ? `${reply} min` : '–'} tone={reply == null ? 'neutral' : reply <= 15 ? 'ok' : reply <= 30 ? 'warn' : 'bad'}
          sub={<><Change now={reply} before={before.medianReplyMinutes} lowerIsBetter unit=" min" />{' '}Aim: 15 min</>}
          spark={<Spark values={last.map((d) => d.medianReplyMinutes)} />} />
        <Tile icon={PhoneCall} label="Late call backs" value={String(cb.late)} tone={cb.late === 0 ? 'ok' : cb.late > 10 ? 'bad' : 'warn'}
          sub={cb.lateByOwner.length > 0 ? cb.lateByOwner.slice(0, 3).map((o) => `${o.who} ${o.late}`).join(' · ') : `${cb.open} open`}
          spark={<Spark values={last.map((d) => d.lateCallbacks)} tone="bad" />} />
        <Tile icon={MessageCircle} label="Chats waiting" value={String(data.chatsUnanswered)} tone={data.chatsUnanswered === 0 ? 'ok' : 'warn'}
          sub="Wrote last, over 30 minutes ago" spark={<Spark values={last.map((d) => d.chatsWaiting)} tone="bad" />} />
        <Tile icon={IndianRupee} label="Ads cost per patient" value={spend.costPerAdPatient != null ? rupees(spend.costPerAdPatient) : spend.adPatients === 0 && (spend.googleAds ?? 0) + (spend.meta ?? 0) > 0 ? 'No patient yet' : '–'}
          tone={spend.costPerAdPatient == null && (spend.googleAds ?? 0) + (spend.meta ?? 0) > 0 ? 'bad' : 'neutral'}
          sub={`Google ${rupees(spend.googleAds)} · Meta ${rupees(spend.meta)} · ${spend.adPatients} came from ads`} />
      </div>

      <div className="im-two">
        <Funnel data={data} />
        <section className="crm-card im-card" aria-labelledby="im-src">
          <div className="im-card-head"><h2 id="im-src" className="im-h2">By source</h2></div>
          <ul className="im-src">
            {now.bySource.map((s) => {
              const r = pct(s.arrived, s.leads) ?? 0;
              return (
                <li key={s.source}>
                  <div className="im-src-top"><span>{s.label}</span><span className="im-src-came">{s.arrived} of {s.leads} came · {r}%</span></div>
                  <div className="im-bar-track thin"><div className="im-bar" style={{ width: `${Math.max(r, s.leads > 0 ? 1 : 0)}%` }} /></div>
                  <div className="im-src-sub">{s.replied} replied · {s.booked} booked{s.admitted > 0 ? ` · ${s.admitted} admitted` : ''}</div>
                </li>
              );
            })}
            {now.bySource.length === 0 && <li className="crm-sub">No leads in these days.</li>}
          </ul>
          <p className="crm-sub im-foot">Visits booked in these days: {now.visitsDue}, came {now.visitsCame}.</p>
        </section>
      </div>

      <Trend history={history} />
      <p className="crm-sub im-foot">{data.note}{spend.note ? ` ${spend.note}` : ''}</p>
    </div>
  );
}

/** Leads per day with the patients who came inside each bar. */
function Trend({ history }: { history: DayStat[] }) {
  const days = history.slice(-28);
  if (days.length < 3) return null;
  const max = Math.max(...days.map((d) => d.leads), 1);
  return (
    <section className="crm-card im-card" aria-labelledby="im-trend">
      <div className="im-card-head">
        <h2 id="im-trend" className="im-h2">Last {days.length} days</h2>
        <div className="im-legend"><span className="im-key k-leads" /> leads a day <span className="im-key k-came" /> patients who came</div>
      </div>
      <div className="im-trend" role="img" aria-label={`Leads and patients who came per day, ${day(days[0].day)} to ${day(days[days.length - 1].day)}`}>
        {days.map((d) => (
          <div key={d.day} className="im-tcol" title={`${day(d.day)}: ${d.leads} leads, ${d.booked} booked, ${d.arrived} came`}>
            <div className="im-tbar" style={{ height: `${(100 * d.leads) / max}%` }} />
          </div>
        ))}
      </div>
      <div className="im-tcame-row" aria-hidden="true">
        {days.map((d) => <div key={d.day} className="im-tcame-cell">{d.arrived > 0 ? <span>{d.arrived}</span> : null}</div>)}
      </div>
      <div className="im-taxis"><span>{day(days[0].day)}</span><span>{day(days[days.length - 1].day)}</span></div>
    </section>
  );
}
