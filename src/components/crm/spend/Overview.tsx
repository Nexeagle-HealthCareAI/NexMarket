'use client';

import { useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { Skeleton, useLoader } from '@/components/crm/ui';
import { Analytics } from './Analytics';
import { dayText, monthText, NATURE, rs, type Data, type Person } from './shared';

interface Route { key: string; label: string; spend: number; came: number; perPatient: number | null }
interface WaCost { marketing: number; utility: number; free: number; cost: number; marketingCost: number; utilityCost: number; rateMarketing: number; rateUtility: number }
interface Brought { spent: number; leads: number; came: number; perPatient: number | null; prevPerPatient: number | null; routes: Route[]; whatsapp?: WaCost; whatsappMeta?: number | null }

type Tone = 'approve' | 'late' | 'owe' | 'budget';
interface Need { key: string; tone: Tone; tag: string; title: string; sub: string; btn: string; primary?: boolean; act: () => void }

const pct = (a: number, b: number) => (b > 0 ? Math.round(((a - b) / b) * 100) : null);

/**
 * Marketing spend → Overview: how much was spent against the days before, fixed against changing, money in hand and what a
 * patient cost; the things that need someone now; where the money went, kind by kind; and what it brought.
 */
export function Overview({ data, go, openProject, openMember, onSettle, onNoBill }: {
  data: Data; go: (tab: string) => void; openProject: (id: string) => void; openMember: (id: string) => void;
  onSettle: (p: Person) => void; onNoBill: () => void;
}) {
  const brought = useLoader(() => crm.get<Brought>(`/api/v1/spend/brought?from=${data.from}&to=${data.to}`), [data.from, data.to]);
  const [more, setMore] = useState(false);
  const b = brought.data;
  const label = Object.fromEntries(data.categories.map((c) => [c.key, c])) as Record<string, Data['categories'][number]>;
  const ch = pct(data.total, data.prevTotal);
  const total = data.constant + data.variable;
  const withTeam = Math.max(0, data.held - data.heldByManagers);

  // What needs someone now, most urgent first.
  const needs: Need[] = [];
  if (data.waiting.length) {
    const who = [...new Set(data.waiting.map((e) => e.agentName).filter(Boolean))].slice(0, 3).join(', ');
    needs.push({ key: 'approve', tone: 'approve', tag: 'Approve', title: `${data.waiting.length} ${data.waiting.length === 1 ? 'expense' : 'expenses'} from the app · ${rs(data.waiting.reduce((s, e) => s + e.amount, 0))}`, sub: `From ${who}${data.waiting.some((e) => !e.hasBill) ? ' · some without a bill' : ' · bills attached'}`, btn: 'Review', primary: true, act: () => go('expenses') });
  }
  const c = data.commitments;
  if (c.overdueCount > 0) {
    const late = c.upcoming.filter((u) => u.late);
    needs.push({ key: 'late', tone: 'late', tag: 'Overdue', title: late.length === 1 ? `${late[0].title} · ${rs(late[0].left)}` : `${c.overdueCount} fixed payments · ${rs(c.overdueSum)}`, sub: late.length ? `Due ${late.map((u) => dayText(u.dueOn)).slice(0, 3).join(', ')}` : 'Past their due day', btn: 'Pay now', primary: true, act: () => go('fixed') });
  }
  data.people.filter((p) => p.balance.net < 0).slice(0, 3).forEach((p) => needs.push({
    key: `owe-${p.agentId}`, tone: 'owe', tag: 'We owe', title: `${p.name} spent ${rs(p.balance.owed)} more than they were given`, sub: 'Settle so their balance is clear', btn: 'Settle', act: () => onSettle(p),
  }));
  if (c.salaryLeft > 0 || c.salaryLeftEarlier > 0) needs.push({
    key: 'salary', tone: 'owe', tag: 'Salaries', title: `${monthText(c.month)} salaries · ${rs(c.salaryLeft)} left to pay`, sub: c.salaryLeftEarlier > 0 ? `${rs(c.salaryLeftEarlier)} still owed from earlier months` : `${rs(c.salaryPaid)} of ${rs(c.salaryDue)} paid`, btn: 'Open', act: () => go('team'),
  });
  data.byProject.filter((p) => p.projectId && p.status !== 'closed' && p.budget && (p.usedPct ?? 0) >= 90).slice(0, 2).forEach((p) => needs.push({
    key: `b-${p.projectId}`, tone: 'budget', tag: (p.usedPct ?? 0) > 100 ? 'Over budget' : 'Budget', title: `${p.name} at ${p.usedPct}% of its budget`, sub: `${rs(p.spentAllTime)} of ${rs(p.budget)} spent`, btn: 'Open', act: () => openProject(p.projectId!),
  }));
  const noBill = data.items.filter((e) => e.status === 'approved' && !e.hasBill && e.amount >= 1000 && !e.salaryMonth && !e.recurringId);
  if (noBill.length) needs.push({ key: 'bill', tone: 'owe', tag: 'No bill', title: `${noBill.length} ${noBill.length === 1 ? 'expense' : 'expenses'} over ₹1,000 ${noBill.length === 1 ? 'has' : 'have'} no bill`, sub: 'Ask for a photo of each bill', btn: 'See them', act: onNoBill });

  const kinds = Object.entries(data.byCategory).filter(([, v]) => v > 0).sort((a, b2) => b2[1] - a[1]);
  const prev = data.prevByCategory ?? {};
  const max = Math.max(1, ...kinds.map(([k, v]) => Math.max(v, prev[k] ?? 0)));
  const per = b?.perPatient ?? null;
  const perCh = per != null && b?.prevPerPatient ? per - b.prevPerPatient : null;

  return (
    <div className="sp2">
      <section className="sp2-kpis" aria-label="These dates in numbers">
        <div className="crm-card sp2-kpi">
          <span>Spent</span><strong>{rs(data.total)}</strong>
          <small className={ch != null && ch > 15 ? 'is-warn' : undefined}>{ch == null ? `${dayText(data.from)} – ${dayText(data.to)}` : `${ch > 0 ? '↑' : ch < 0 ? '↓' : ''} ${Math.abs(ch)}% on ${dayText(data.prevFrom)} – ${dayText(data.prevTo)} (${rs(data.prevTotal)})`}</small>
        </div>
        <div className="crm-card sp2-kpi">
          <span>Fixed and changing</span>
          <span className="sp2-split" role="img" aria-label={`Fixed ${rs(data.constant)}, changing ${rs(data.variable)}`}>
            {total > 0 ? <><i style={{ width: `${(data.constant / total) * 100}%`, background: NATURE.constant.color }} /><i style={{ width: `${(data.variable / total) * 100}%`, background: NATURE.variable.color }} /></> : <i style={{ width: '100%' }} />}
          </span>
          <small><b>{rs(data.constant)}</b> fixed · <b>{rs(data.variable)}</b> changing</small>
        </div>
        <div className="crm-card sp2-kpi">
          <span>Money in hand</span><strong>{rs(data.held)}</strong>
          <small>{rs(data.heldByManagers)} with money managers · {rs(withTeam)} with the team{data.owed ? ` · we owe ${rs(data.owed)}` : ''}</small>
        </div>
        <div className="crm-card sp2-kpi">
          <span>Cost per patient</span><strong>{!b ? '…' : per == null ? '—' : rs(per)}</strong>
          <small className={perCh != null && perCh < 0 ? 'is-ok' : perCh != null && perCh > 0 ? 'is-warn' : undefined}>
            {!b ? ' ' : per == null ? 'No patients counted from leads in these dates yet' : `${perCh != null ? `${perCh < 0 ? '↓' : '↑'} ${rs(Math.abs(perCh))} on the days before · ` : ''}${b.came} ${b.came === 1 ? 'patient' : 'patients'} from ${b.leads} leads`}
          </small>
        </div>
      </section>

      <div className="sp2-split-row">
        <section className="crm-card sp2-box sp2-needs" aria-labelledby="sp2-need">
          <div className="sp2-head"><h2 id="sp2-need" className="crm-h2">Needs you</h2><span className="crm-sub">{needs.length ? `${needs.length} ${needs.length === 1 ? 'thing' : 'things'}` : ''}</span></div>
          {needs.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Nothing is waiting: no approvals, nothing overdue, nobody owed.</p> : needs.map((n) => (
            <div key={n.key} className="sp2-need">
              <div>
                <div className="sp2-need-top"><span className={`sp2-tag is-${n.tone}`}>{n.tag}</span><strong>{n.title}</strong></div>
                <span className="crm-sub">{n.sub}</span>
              </div>
              <button type="button" className={`crm-btn is-sm${n.primary ? '' : ' is-secondary'}`} onClick={n.act}>{n.btn}</button>
            </div>
          ))}
        </section>

        <div className="sp2-col">
          <section className="crm-card sp2-box" aria-labelledby="sp2-where">
            <div className="sp2-head"><h2 id="sp2-where" className="crm-h2">Where it went</h2><span className="crm-sub">The grey bar is the same number of days before</span></div>
            {kinds.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Nothing spent in these dates.</p> : kinds.map(([k, v]) => {
              const p = prev[k] ?? 0;
              const d = pct(v, p);
              const kind = label[k];
              return (
                <div key={k} className="sp2-kind">
                  <span className="sp2-kind-name"><i style={{ background: kind?.color ?? '#6b7280' }} aria-hidden />{kind?.label ?? k}</span>
                  <span className="sp2-kind-track" aria-hidden><i className="is-prev" style={{ width: `${(p / max) * 100}%` }} /><i style={{ width: `${(v / max) * 100}%`, background: kind?.color ?? '#6b7280' }} /></span>
                  <strong>{rs(v)}</strong>
                  <span className={d != null && d > 25 ? 'is-warn' : undefined}>{d == null ? 'new' : d === 0 ? 'same' : `${d > 0 ? '↑' : '↓'} ${Math.abs(d)}%`}</span>
                </div>
              );
            })}
          </section>

          <section className="crm-card sp2-box" aria-labelledby="sp2-brought">
            <div className="sp2-head"><h2 id="sp2-brought" className="crm-h2">What it brought</h2><span className="crm-sub">Last 90 days, from leads NexMarket followed to each</span></div>
            {!b ? <Skeleton h={140} /> : (
              <div className="crm-table-wrap">
                <table className="crm-table">
                  <thead><tr><th scope="col">Spent on</th><th scope="col" className="wb-num">Spent</th><th scope="col" className="wb-num">Patients</th><th scope="col" className="wb-num">Per patient</th></tr></thead>
                  <tbody>
                    {b.routes.map((r) => (
                      <tr key={r.key}>
                        <td>{r.label}</td>
                        <td className="wb-num">{r.spend ? rs(r.spend) : '—'}</td>
                        <td className="wb-num">{r.came || '—'}</td>
                        <td className="wb-num"><strong className={r.perPatient == null ? 'crm-sub' : r.perPatient > (per ?? Infinity) ? 'sp2-warn' : 'sp2-ok'}>{r.perPatient != null ? rs(r.perPatient) : r.spend ? 'none yet' : 'not running'}</strong></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            <p className="crm-sub" style={{ margin: 0 }}>Salaries, rent and field visits are shared across everything, so they count in the cost per patient above but not in these rows. Ads and posters show here once their cost is entered on their tracked link.</p>
          </section>

          {b?.whatsapp && (
            <section className="crm-card sp2-box" aria-labelledby="sp2-wa">
              <div className="sp2-head"><h2 id="sp2-wa" className="crm-h2">WhatsApp messages</h2><span className="crm-sub">{b.whatsappMeta != null ? `${rs(Math.round(b.whatsappMeta))} to Meta in these dates` : `About ${rs(Math.round(b.whatsapp.cost))} to Meta in these dates`}</span></div>
              <div className="sp2-kind">
                <span className="sp2-kind-name"><i style={{ background: '#b45309' }} aria-hidden />Marketing</span>
                <span className="crm-sub">{b.whatsapp.marketing.toLocaleString('en-IN')} × ₹{b.whatsapp.rateMarketing}</span>
                <strong>{rs(Math.round(b.whatsapp.marketingCost))}</strong><span />
              </div>
              <div className="sp2-kind">
                <span className="sp2-kind-name"><i style={{ background: '#2563eb' }} aria-hidden />Reminders and updates</span>
                <span className="crm-sub">{b.whatsapp.utility.toLocaleString('en-IN')} × ₹{b.whatsapp.rateUtility}</span>
                <strong>{rs(Math.round(b.whatsapp.utilityCost))}</strong><span />
              </div>
              <div className="sp2-kind">
                <span className="sp2-kind-name"><i style={{ background: '#9ca3af' }} aria-hidden />Replies in a chat</span>
                <span className="crm-sub">{b.whatsapp.free.toLocaleString('en-IN')} free</span>
                <strong>₹0</strong><span />
              </div>
              <p className="crm-sub" style={{ margin: 0 }}>{b.whatsappMeta != null
                ? <>The total is Meta&apos;s own figure (WhatsApp → Billing); the rows are counted from the messages NexMarket sent. Add Meta&apos;s invoice as an expense when it comes, so the cost per patient includes it.</>
                : <>Worked out from the messages NexMarket sent, at Meta&apos;s India rates, because Meta&apos;s figure couldn&apos;t be read. Meta&apos;s invoice is the real figure: add it as an expense when it comes.</>}</p>
            </section>
          )}
        </div>
      </div>

      <button type="button" className="wa-link" style={{ alignSelf: 'flex-start' }} aria-expanded={more} onClick={() => setMore((m) => !m)}>{more ? 'Hide the full analysis' : 'See the full analysis: day by day, by project, by person'}</button>
      {more && <Analytics data={data} go={go} openProject={openProject} openPerson={openMember} />}
    </div>
  );
}
