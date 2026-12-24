'use client';

import { useState } from 'react';
import { ArrowLeft, Download, Pencil } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Empty, ErrorBox, friendlyError, Pill, Skeleton, useLoader, useToast } from '@/components/crm/ui';
import { STATUS, pct, type GameDetail, type Results } from './shared';

const DAYS = [7, 30, 90] as const;

export function GameResults({ id, onBack, onEdit }: { id: string; onBack: () => void; onEdit: () => void }) {
  const [days, setDays] = useState<number>(30);
  const game = useLoader(() => crm.get<GameDetail>(`/api/v1/games/${id}`), [id]);
  const res = useLoader(() => crm.get<Results>(`/api/v1/games/${id}/results?days=${days}`), [id, days]);
  const [toast, showToast] = useToast();
  const g = game.data, r = res.data;

  const csv = async () => {
    try { await crm.download(`/api/v1/games/${id}/plays.csv?days=${days}`, `${g?.slug ?? 'game'}-plays.csv`); }
    catch (e) { showToast(friendlyError(e)); }
  };

  return (
    <>
      {toast}
      <div className="gm-head">
        <button type="button" className="crm-btn is-ghost is-sm" onClick={onBack}><ArrowLeft size={15} aria-hidden /> All games</button>
        <h1 className="crm-h1 gm-h1">{g?.title ?? 'Results'}</h1>
        {g && <Pill tone={STATUS[g.status].tone} dot>{STATUS[g.status].label}</Pill>}
        <span style={{ flex: 1 }} />
        <div className="gm-seg" role="group" aria-label="Period">
          {DAYS.map((n) => <button key={n} type="button" aria-pressed={days === n} className={days === n ? 'on' : ''} onClick={() => setDays(n)}>{n} days</button>)}
        </div>
        <button type="button" className="crm-btn is-secondary is-sm" onClick={csv}><Download size={14} aria-hidden /> CSV</button>
        <button type="button" className="crm-btn is-secondary is-sm" onClick={onEdit}><Pencil size={14} aria-hidden /> Edit, QR codes</button>
      </div>

      {res.error ? <ErrorBox message={res.error} onRetry={res.reload} /> : !r ? <Skeleton h={420} /> : (
        <>
          <div className="crm-kpis">
            <Kpi label="Opened the game" value={r.opened} />
            <Kpi label="Answered at least one" value={r.played} sub={`${pct(r.played, r.opened)}% of opens`} />
            <Kpi label="Finished" value={r.finished} sub={r.averageScore != null ? `average ${r.averageScore} / ${r.questionCount} goals` : undefined} />
            <Kpi label="Tapped WhatsApp" value={r.whatsapp} sub={`${pct(r.whatsapp, r.finished)}% of finishers`} />
            <Kpi label="Sent to friends" value={r.shared} sub="tapped the share button" />
            <Kpi label="WhatsApp chats (leads)" value={r.leads} sub={`${r.arrived} came to the OPD`} />
          </div>

          {r.opened === 0 ? (
            <Empty title="No plays in this period yet">
              <span>Plays appear here a few seconds after someone scans and starts the game.</span>
            </Empty>
          ) : (
            <div className="gm-res">
              <section className="crm-card">
                <h2 className="gm-h2">How far people got</h2>
                <Funnel steps={[['Opened', r.opened], ['Played', r.played], ['Finished', r.finished], ['Sent to friends', r.shared], ['Tapped WhatsApp', r.whatsapp], ['Chatted (lead)', r.leads], ['Came to OPD', r.arrived]]} />
              </section>
              <section className="crm-card">
                <h2 className="gm-h2">Plays by day</h2>
                <Bars rows={r.byDay} />
              </section>
              <section className="crm-card wide">
                <h2 className="gm-h2">What people knew</h2>
                <p className="crm-sub" style={{ marginTop: 0 }}>Share of players who picked the right answer. Low ones are worth a talk at camps and in videos.</p>
                <ol className="gm-know">
                  {r.questions.map((q, i) => {
                    const p = pct(q.right, q.answered);
                    return (
                      <li key={i}>
                        <span className="gm-know-q">{q.q}</span>
                        <span className="gm-meter" aria-hidden><i style={{ width: `${p}%` }} className={p < 50 ? 'low' : p < 75 ? 'mid' : ''} /></span>
                        <span className="gm-know-n">{q.answered ? `${p}%` : '–'} <small>of {q.answered}</small></span>
                      </li>
                    );
                  })}
                </ol>
              </section>
              <section className="crm-card">
                <h2 className="gm-h2">Where they scanned</h2>
                <table className="crm-table"><thead><tr><th>Place</th><th>Opened</th><th>Played</th><th>WhatsApp</th></tr></thead>
                  <tbody>{r.byPlace.map((p) => <tr key={p.code ?? 'link'}><td>{p.name}</td><td>{p.opened}</td><td>{p.played}</td><td>{p.whatsapp}</td></tr>)}</tbody></table>
              </section>
              <section className="crm-card">
                <h2 className="gm-h2">Villages players named</h2>
                {r.villages.length === 0 ? <p className="crm-sub">No one has named a village yet (it&apos;s optional).</p> : (
                  <table className="crm-table"><thead><tr><th>Village</th><th>Players</th></tr></thead>
                    <tbody>{r.villages.map((v) => <tr key={v.village}><td>{v.village}</td><td>{v.players}</td></tr>)}</tbody></table>
                )}
              </section>
              <section className="crm-card wide">
                <h2 className="gm-h2">Latest plays</h2>
                <div className="crm-table-wrap"><table className="crm-table">
                  <thead><tr><th>When</th><th>Place</th><th>Village</th><th>Goals</th><th>Missed</th><th>Finished</th><th>WhatsApp</th></tr></thead>
                  <tbody>{r.recent.map((p) => (
                    <tr key={p.id}>
                      <td>{new Date(p.at).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' })}</td>
                      <td>{p.place}</td><td>{p.village ?? '–'}</td><td>{p.score} / {p.total}</td>
                      <td>{p.wrong.length ? p.wrong.map((n) => `Q${n}`).join(', ') : '–'}</td>
                      <td>{p.finished ? 'Yes' : `${p.answered} answered`}</td><td>{p.whatsapp ? 'Yes' : '–'}</td>
                    </tr>
                  ))}</tbody>
                </table></div>
              </section>
            </div>
          )}
        </>
      )}
    </>
  );
}

function Kpi({ label, value, sub }: { label: string; value: number; sub?: string }) {
  return <div className="crm-card crm-kpi"><span className="crm-kpi-label">{label}</span><span className="crm-kpi-value">{value.toLocaleString('en-IN')}</span>{sub && <span className="crm-sub" style={{ fontSize: 12 }}>{sub}</span>}</div>;
}

function Funnel({ steps }: { steps: [string, number][] }) {
  const top = Math.max(1, steps[0][1]);
  return (
    <ul className="gm-funnel">
      {steps.map(([l, n]) => (
        <li key={l}><span>{l}</span><span className="gm-meter" aria-hidden><i style={{ width: `${Math.max(2, (n * 100) / top)}%` }} /></span><strong>{n}</strong></li>
      ))}
    </ul>
  );
}

function Bars({ rows }: { rows: Results['byDay'] }) {
  const max = Math.max(1, ...rows.map((r) => r.opened));
  const show = rows.length > 31 ? rows.slice(-31) : rows;
  return (
    <div className="gm-bars" role="img" aria-label={`Opened per day, highest ${max}`}>
      {show.map((r) => (
        <span key={r.day} title={`${r.day}: opened ${r.opened}, finished ${r.finished}`}>
          <i style={{ height: `${(r.opened * 100) / max}%` }} /><b style={{ height: `${(r.finished * 100) / max}%` }} />
        </span>
      ))}
    </div>
  );
}
