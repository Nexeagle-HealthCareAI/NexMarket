'use client';

import { Suspense, useCallback, useEffect, useMemo, useState } from 'react';
import { useRouter, useSearchParams } from 'next/navigation';
import { Activity, BarChart3, BookOpen, CalendarDays, History, MapPin, Plus, Search, Tent } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { canEdit as canEditPage, useAccess, place } from '@/lib/crm/access';
import { Pager } from '@/components/crm/Pager';
import { PageTabs, usePageTab } from '@/components/crm/PageTabs';
import { Empty, ErrorBox, friendlyError, PageHead, Pill, rupees, Skeleton, useToast } from '@/components/crm/ui';
import { CampForm } from '@/components/crm/camps/CampForm';
import { CampDetail } from '@/components/crm/camps/CampDetail';
import { DiseaseBoard } from '@/components/crm/camps/disease/DiseaseBoard';
import { CAMP_STATUS, campDate, daysTo, pct, type CampOptions, type CampRow, type CountRow } from '@/components/crm/camps/shared';

import { t as tx, useLang } from '@/lib/i18n';
interface ListRes { items: CampRow[]; total: number; counts: { upcoming: number; past: number; cancelled: number } }
interface RegisterSum {
  people: number; firstDate: string; lastDate: string;
  readings: { people: number; measured: { bp: number; sugar: number; spo2: number }; flags: { highBp: number; veryHighBp: number; highSugar: number; lowSpo2: number } };
  departments: { dept: string; n: number; women: number; men: number; over45: number }[];
  byBlock: { block: string; total: number; top: CountRow[] }[];
}
interface Insights {
  register?: RegisterSum | null;
  camps: number; attended: number; referred: number; arrived: number; prebookedShare: number; spent: number;
  symptoms: CountRow[]; conditions: (CountRow & { dept: string })[];
  byBlock: { block: string; total: number; top: CountRow[] }[];
  byType: { type: string; label: string; camps: number; attended: number; referred: number; arrived: number; spent: number }[];
  ages: { children: number; adults: number; over60: number; women: number; men: number };
}

export default function CampsPageWrap() {
  useLang();
  return <Suspense fallback={<main className="crm-page"><Skeleton h={480} /></main>}><CampsPage /></Suspense>;
}

function CampsPage() {
  useLang();
  const params = useSearchParams();
  const router = useRouter();
  const openId = params.get('id');
  const { access } = useAccess();
  const editable = canEditPage(access, 'camps');
  const [tab, setTab] = usePageTab(['upcoming', 'past', 'disease', 'insights', 'playbook'] as const, 'upcoming');
  const [options, setOptions] = useState<CampOptions | null>(null);
  const [planning, setPlanning] = useState(false);
  const [counts, setCounts] = useState<ListRes['counts'] | null>(null);
  const [toast, showToast] = useToast();
  useEffect(() => { crm.get<CampOptions>('/api/v1/camps/options').then(setOptions).catch(() => undefined); }, []);
  const open = (id: string | null) => router.push(id ? `/admin/camps?id=${id}` : '/admin/camps', { scroll: true });

  return (
    <main className="crm-page">
      <PageHead title={tx("Health camps")} sub={tx("Plan camps, pre-book people, record what each person came with and what the doctors found, and follow up everyone who needs the {a}.", { a: tx(place()) })}>
        {editable && !openId && <button type="button" className="crm-btn" onClick={() => setPlanning(true)}><Plus size={16} aria-hidden />{" "}{tx("Plan a camp")}</button>}
      </PageHead>

      {openId ? <CampDetail key={openId} id={openId} options={options} canEdit={editable} onBack={() => open(null)} toast={showToast} /> : (
        <>
          <PageTabs label={tx("Camps views")} value={tab} onChange={setTab} tabs={[
            { key: 'upcoming', label: 'Upcoming', icon: CalendarDays, count: counts?.upcoming },
            { key: 'past', label: 'Past camps', icon: History, count: counts?.past },
            { key: 'disease', label: 'Disease data', icon: Activity },
            { key: 'insights', label: 'What camps find', icon: BarChart3 },
            { key: 'playbook', label: 'Marketing playbook', icon: BookOpen },
          ]} />
          {(tab === 'upcoming' || tab === 'past') && <CampList when={tab} onOpen={open} onCounts={setCounts} canPlan={editable} onPlan={() => setPlanning(true)} />}
          {tab === 'disease' && <DiseaseBoard toast={showToast} />}
          {tab === 'insights' && <InsightsView />}
          {tab === 'playbook' && <Playbook />}
        </>
      )}
      {planning && <CampForm options={options} onClose={() => setPlanning(false)} onSaved={(id) => { setPlanning(false); showToast(tx("Camp planned. Its marketing checklist is ready.")); open(id); }} />}
      {toast}
    </main>
  );
}

function CampList({ when, onOpen, onCounts, canPlan, onPlan }: { when: 'upcoming' | 'past'; onOpen: (id: string) => void; onCounts: (c: ListRes['counts']) => void; canPlan: boolean; onPlan: () => void }) {
  useLang();
  const [q, setQ] = useState('');
  const [qd, setQd] = useState('');
  const [page, setPage] = useState(1);
  const [data, setData] = useState<ListRes | null>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => { const t = setTimeout(() => setQd(q.trim()), 300); return () => clearTimeout(t); }, [q]);
  const qs = useMemo(() => new URLSearchParams({ when, page: String(page), pageSize: '12', ...(qd ? { q: qd } : {}) }).toString(), [when, page, qd]);
  const load = useCallback(async () => {
    try { const r = await crm.get<ListRes>(`/api/v1/camps?${qs}`); setData(r); onCounts(r.counts); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [qs, onCounts]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  return (
    <div className="cp-list">
      <label className="ch-search" style={{ margin: 0, maxWidth: 420 }}>
        <Search size={16} aria-hidden /><span className="crm-sr">{tx("Search camps")}</span>
        <input value={q} onChange={(e) => { setQ(e.target.value); setPage(1); }} placeholder={tx("Name, code, block or venue")} />
      </label>
      {error && <ErrorBox message={error} onRetry={load} />}
      {!data ? <Skeleton h={300} /> : data.items.length === 0 ? (
        <Empty title={when === 'upcoming' ? tx("No camps planned") : tx("No past camps yet")}>
          {when === 'upcoming' && canPlan && <button type="button" className="crm-btn" onClick={onPlan}><Plus size={16} aria-hidden />{" "}{tx("Plan a camp")}</button>}
        </Empty>
      ) : (
        <div className="cp-grid">
          {data.items.map((c) => {
            const st = CAMP_STATUS[c.status] ?? CAMP_STATUS.planned;
            const left = daysTo(c.date);
            return (
              <button key={c.id} type="button" className="crm-card cp-card" onClick={() => onOpen(c.id)}>
                <span className="cp-card-top">
                  <span className="cp-date"><strong>{new Date(`${c.date}T00:00:00Z`).getUTCDate()}</strong>{new Intl.DateTimeFormat('en-IN', { month: 'short', timeZone: 'UTC' }).format(new Date(`${c.date}T00:00:00Z`))}</span>
                  <span className="cp-card-title">
                    <strong>{c.title}</strong>
                    <span className="crm-cell-sub"><MapPin size={12} aria-hidden /> {[c.venue, c.block].filter(Boolean).join(', ') || '—'}</span>
                  </span>
                  <Pill tone={st.tone}>{tx(st.label)}</Pill>
                </span>
                <span className="cp-card-meta">{c.typeLabel} · {campDate(c.date)}{when === 'upcoming' && left >= 0 ? ` · ${left === 0 ? 'today' : left === 1 ? 'tomorrow' : `in ${left} days`}` : ''}{tx(" · code ")}{c.code}</span>
                <span className="cp-card-nums">
                  <span><strong>{c.booked}</strong> {when === 'upcoming' ? tx("booked of {a}", { a: c.capacity }) : 'registered'}</span>
                  <span><strong>{c.attended}</strong> seen</span>
                  <span><strong>{c.referred}</strong> to {place()}</span>
                  <span><strong>{c.arrived}</strong> came</span>
                </span>
                {when === 'upcoming' ? (
                  <span className="cp-card-plan"><span className="cp-progress"><span style={{ width: `${pct(c.checklistDone, c.checklistTotal)}%` }} /></span>{tx("Plan {a}/{b}", { a: c.checklistDone, b: c.checklistTotal })}</span>
                ) : (
                  <span className="cp-card-plan">{c.spent ? `${rupees(c.spent)} spent${c.arrived ? ` · ${rupees(Math.round(c.spent / c.arrived))} per ${place()} visit` : ''}` : tx("Cost not recorded")}</span>
                )}
              </button>
            );
          })}
        </div>
      )}
      {data && <Pager page={page} pages={Math.max(1, Math.ceil(data.total / 12))} total={data.total} size={12} onPage={setPage} noun="camps" compact />}
    </div>
  );
}

function Bars({ rows, tone, suffix }: { rows: CountRow[]; tone: string; suffix?: (r: CountRow) => string }) {
  useLang();
  const max = Math.max(1, ...rows.map((r) => r.n));
  if (rows.length === 0) return <span className="crm-cell-sub">{tx("Nothing recorded yet.")}</span>;
  return (
    <div className="cp-bars">
      {rows.map((r) => (
        <div key={r.code} className="cp-bar-row">
          <span title={suffix?.(r)}>{tx(r.label)}{suffix && <span className="crm-cell-sub"> · {suffix(r)}</span>}</span>
          <span className="crm-bar"><span style={{ width: `${pct(r.n, max)}%`, background: tone }} /></span>
          <strong>{r.n}</strong>
        </div>
      ))}
    </div>
  );
}

const PERIODS = [{ d: 90, l: '3 months' }, { d: 180, l: '6 months' }, { d: 365, l: '12 months' }];

/** What the camp sheets entered under Disease data show: people seen, readings out of range and the departments they need. */
function RegisterCard({ r }: { r: RegisterSum }) {
  useLang();
  const f = r.readings.flags, m = r.readings.measured;
  const max = Math.max(1, ...r.departments.map((x) => x.n));
  return (
    <section className="crm-card">
      <div className="crm-card-head">
        <div>
          <h2 className="crm-h2">{tx("From camp sheets entered under Disease data")}</h2>
          <p className="crm-sub" style={{ margin: '4px 0 0' }}>
            {tx("{a} people seen", { a: r.people.toLocaleString('en-IN') })}{m.bp ? tx(" · high BP in {a} of {b} ({c}%)", { a: f.highBp, b: m.bp, c: pct(f.highBp, m.bp) }) + (f.veryHighBp ? tx(", {a} at 180/110 or more", { a: f.veryHighBp }) : '') : ''}
            {m.spo2 ? tx(" · low SpO2 in {a}", { a: f.lowSpo2 }) : ''}{m.sugar ? tx(" · high sugar in {a} of {b}", { a: f.highSugar, b: m.sugar }) : tx(" · sugar not measured")}
          </p>
        </div>
      </div>
      <ul className="dz-bars dz-dept">
        {r.departments.filter((x) => x.dept !== 'Not matched to a department').map((x) => (
          <li key={x.dept}>
            <div className="dz-dept-row">
              <span className="dz-bar-l"><span>{x.dept}</span><span className="crm-cell-sub">{tx("{a}% women · {b} aged 45+", { a: pct(x.women, x.women + x.men), b: x.over45 })}</span></span>
              <span className="dz-bar-t"><span style={{ width: `${Math.max(2, (x.n / max) * 100)}%` }} /></span>
              <span className="dz-bar-n">{x.n}</span>
            </div>
          </li>
        ))}
      </ul>
      <p className="crm-sub" style={{ fontSize: 12.5 }}>{tx("Departments are worked out from the complaint written on each sheet. The AI analyst under Disease data turns this into a camp plan.")}</p>
    </section>
  );
}

function InsightsView() {
  useLang();
  const [days, setDays] = useState(365);
  const [d, setD] = useState<Insights | null>(null);
  const [error, setError] = useState<string | null>(null);
  const load = useCallback(async () => {
    try { setD(await crm.get<Insights>(`/api/v1/camps/insights?days=${days}`)); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, [days]);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);
  if (error && !d) return <ErrorBox message={error} onRetry={load} />;
  return (
    <div className="cp-insights">
      <div className="crm-chips">{PERIODS.map((p) => <button key={p.d} type="button" className="crm-chip" aria-pressed={days === p.d} onClick={() => setDays(p.d)}>{tx(p.l)}</button>)}</div>
      {!d ? <Skeleton h={400} /> : (
        <>
          <section className="ld-kpis">
            <div className="crm-card ld-kpi"><span className="crm-kpi-label">{tx("Camps")}</span><span className="ld-kpi-value">{d.camps}</span></div>
            <div className="crm-card ld-kpi"><span className="crm-kpi-label">{tx("People seen")}</span><span className="ld-kpi-value">{d.attended}</span><span className="ld-kpi-sub">{tx("{a}% pre-booked", { a: d.prebookedShare })}</span></div>
            <div className="crm-card ld-kpi"><span className="crm-kpi-label">{tx("Sent to the {a}", { a: tx(place()) })}</span><span className="ld-kpi-value">{d.referred}</span><span className="ld-kpi-sub">{tx("{a}% of seen", { a: pct(d.referred, d.attended) })}</span></div>
            <div className="crm-card ld-kpi is-ok"><span className="crm-kpi-label">{tx("Came to the {a}", { a: tx(place()) })}</span><span className="ld-kpi-value">{d.arrived}</span><span className="ld-kpi-sub">{tx("{a}% of referred", { a: pct(d.arrived, d.referred) })}</span></div>
            <div className="crm-card ld-kpi"><span className="crm-kpi-label">{tx("Cost per {a} visit", { a: tx(place()) })}</span><span className="ld-kpi-value">{d.arrived ? rupees(Math.round(d.spent / d.arrived)) : '—'}</span><span className="ld-kpi-sub">{tx("{a} spent", { a: rupees(d.spent) })}</span></div>
          </section>
          {d.register && <RegisterCard r={d.register} />}
          <div className="crm-row">
            <section className="crm-card grow-1" style={{ flexBasis: 380 }}>
              <div className="crm-card-head"><h2 className="crm-h2">{tx("Most common findings")}</h2></div>
              <Bars rows={d.conditions} tone="var(--accent)" suffix={(r) => (r as CountRow & { dept?: string }).dept ?? ''} />
            </section>
            <section className="crm-card grow-1" style={{ flexBasis: 380 }}>
              <div className="crm-card-head"><h2 className="crm-h2">{tx("Most common symptoms")}</h2></div>
              <Bars rows={d.symptoms} tone="#7c3aed" />
            </section>
          </div>
          <div className="crm-row">
            <section className="crm-card grow-1" style={{ flexBasis: 380 }}>
              <div className="crm-card-head"><h2 className="crm-h2">{tx("Which camps bring patients")}</h2></div>
              {d.byType.length === 0 ? <span className="crm-cell-sub">{tx("No camps yet.")}</span> : (
                <div className="crm-table-wrap"><table className="crm-table">
                  <thead><tr><th>{tx("Type")}</th><th style={{ textAlign: 'right' }}>{tx("Camps")}</th><th style={{ textAlign: 'right' }}>{tx("Seen")}</th><th style={{ textAlign: 'right' }}>To {place()}</th><th style={{ textAlign: 'right' }}>{tx("Came")}</th><th style={{ textAlign: 'right' }}>{tx("₹ per visit")}</th></tr></thead>
                  <tbody>{d.byType.map((t) => (
                    <tr key={t.type}><td><strong>{tx(t.label)}</strong></td><td className="num" style={{ textAlign: 'right' }}>{t.camps}</td><td className="num" style={{ textAlign: 'right' }}>{t.attended}</td>
                      <td className="num" style={{ textAlign: 'right' }}>{t.referred}</td><td className="num" style={{ textAlign: 'right', fontWeight: 700 }}>{t.arrived}</td>
                      <td className="num" style={{ textAlign: 'right' }}>{t.arrived && t.spent ? rupees(Math.round(t.spent / t.arrived)) : '—'}</td></tr>
                  ))}</tbody>
                </table></div>
              )}
            </section>
            <section className="crm-card grow-1" style={{ flexBasis: 380 }}>
              <div className="crm-card-head"><h2 className="crm-h2">{tx("What each block needs")}</h2></div>
              {(d.byBlock.length ? d.byBlock : d.register?.byBlock ?? []).length === 0 ? <span className="crm-cell-sub">{tx("No findings yet.")}</span> : (
                <ul className="crm-list">{(d.byBlock.length ? d.byBlock : d.register?.byBlock ?? []).slice(0, 12).map((b) => (
                  <li key={b.block}><span style={{ flex: 1, minWidth: 0 }}><strong>{b.block}</strong>
                    <span className="crm-cell-sub wl-sub">{b.top.map((t) => `${tx(t.label)} (${t.n})`).join(' · ')}</span></span></li>
                ))}</ul>
              )}
              <p className="crm-sub" style={{ fontSize: 12.5 }}>{tx("Plan the next camp in each block around its top findings.")}</p>
            </section>
          </div>
        </>
      )}
    </div>
  );
}

const PLAYBOOK: { title: string; points: string[] }[] = [
  { title: 'Pick the camp from the data', points: [
    'Choose the block and type from “What camps find” and the panchayat survey answers: where joint pain, BP or eye problems are common, run that camp.',
    'Go where partners are strong but referrals are low: a camp wakes up a quiet area. Panchayat coverage shows these.',
    'Match the camp to a department with free OPD slots in the following week, so referred patients can be seen quickly.',
  ] },
  { title: 'Build demand before the day', points: [
    `Partner with the local mukhiya, ASHA workers and RMP doctors. Ask each ASHA to bring 10 people who need a check-up; credit them for those who come to the ${place()}.`,
    'QR posters with the camp code at the PHC, chemists, schools and the haat. Scanning books a token on WhatsApp.',
    'WhatsApp broadcast to all partners in the block a week before, a reminder 2 days before, and a mic or e-rickshaw announcement the day before.',
    'Aim for at least half the slots pre-booked. Pre-booked people come with old reports and usually need care.',
  ] },
  { title: 'Make the day count', points: [
    'One registration desk with token numbers, then screening (BP, sugar, SpO2, weight), then the doctor. Record symptoms and findings for everyone.',
    'Ask for consent before writing health details. It builds trust and is needed for follow-up.',
    `Give each referred patient a ${place()} slip: department, date to come, desk number and any camp discount.`,
    'Take photos and a 30-second video (with permission) for WhatsApp status and social media.',
  ] },
  { title: tx("Turn findings into {a} visits", { a: tx(place()) }), points: [
    'Everyone the doctor refers lands in the Leads inbox. Call within 2 days and book the visit; reply-time matters most.',
    'Offer a clear reason to come: free consultation, a discounted test, or the same doctor from the camp.',
    `Track who came (Came to ${place()}) and the cost per ${place()} visit for each camp type and block.`,
  ] },
  { title: 'Keep partners and the village engaged', points: [
    'Thank-you WhatsApp to partners with how many people they brought, and credit referral payments promptly.',
    `Share a short update in the village: “120 people screened, 18 helped at the ${place()}”.`,
    'Repeat successful camps every 3–4 months in the same place; people come back with family.',
  ] },
];

function Playbook() {
  useLang();
  return (
    <div className="cp-playbook">
      <div className="ld-banner"><Tent size={18} aria-hidden /><span>{tx("Every new camp gets this as its checklist (Marketing plan). Change any camp's steps to suit it.")}</span></div>
      <div className="cp-play-grid">
        {PLAYBOOK.map((s, i) => (
          <section key={s.title} className="crm-card cp-play">
            <span className="wa-num">{i + 1}</span>
            <h2 className="crm-h2">{s.title}</h2>
            <ul>{s.points.map((p) => <li key={p}>{p}</li>)}</ul>
          </section>
        ))}
      </div>
    </div>
  );
}
