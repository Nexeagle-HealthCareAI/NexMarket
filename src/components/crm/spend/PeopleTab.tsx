'use client';

import { ArrowRight } from 'lucide-react';
import { Empty, Pill } from '@/components/crm/ui';
import { rs, type Data, type Person } from './shared';

type Move = { agentId?: string; kind?: 'given' | 'returned'; amount?: number };

/**
 * Marketing spend → People and cash: where the money is now, as a left-to-right chain (received, with money managers,
 * with the team, spent), and a card per person with what they were given, spent and have waiting, and the one thing to do.
 */
export function PeopleTab({ data, editable, onPerson, onMove }: { data: Data; editable: boolean; onPerson: (id: string) => void; onMove: (m: Move) => void }) {
  const withTeam = Math.max(0, data.held - data.heldByManagers);
  const flow = [
    { label: 'Received in these dates', v: data.fundsIn, sub: `${data.funds.length} ${data.funds.length === 1 ? 'payment' : 'payments'} in`, tone: '' },
    { label: 'With money managers', v: data.heldByManagers, sub: data.people.filter((p) => p.manager).map((p) => p.name).join(', ') || 'none named yet', tone: 'is-blue' },
    { label: 'With the team', v: withTeam, sub: `${data.people.filter((p) => !p.manager && p.balance.net > 0).length} people hold money`, tone: 'is-warm' },
    { label: 'Spent in these dates', v: data.total, sub: `${data.items.filter((e) => e.status === 'approved').length} expenses`, tone: '' },
  ];
  const order = (p: Person) => (p.manager ? 0 : p.balance.net < 0 ? 1 : p.balance.net > 0 ? 2 : 3);
  const people = [...data.people].sort((a, b) => order(a) - order(b) || Math.abs(b.balance.net) - Math.abs(a.balance.net));

  return (
    <div className="sp2">
      <section className="crm-card sp2-box" aria-labelledby="sp2-flow">
        <h2 id="sp2-flow" className="crm-h2" style={{ margin: 0 }}>Where the money is now</h2>
        <div className="sp2-flow">
          {flow.map((f, i) => (
            <div key={f.label} className="sp2-flow-step">
              <div className={`sp2-flow-box ${f.tone}`}><span>{f.label}</span><strong>{rs(f.v)}</strong><small>{f.sub}</small></div>
              {i < flow.length - 1 && <ArrowRight size={18} aria-hidden className="sp2-flow-arrow" />}
            </div>
          ))}
        </div>
        {data.owed > 0 && <p className="crm-sub" style={{ margin: 0 }}>The team spent {rs(data.owed)} more than they were given. Settle it from their card below.</p>}
      </section>

      <h2 className="crm-h2 ms-h">People</h2>
      {people.length === 0 ? (
        <section className="crm-card"><Empty title="Nobody holds money yet"><span className="crm-sub">Give a person an advance, or record money a person received: they appear here with what they hold.</span></Empty></section>
      ) : (
        <div className="sp2-people">
          {people.map((p) => {
            const got = p.balance.given + (p.balance.received ?? 0) + (p.balance.handedBack ?? 0);
            return (
              <article key={p.agentId} className="crm-card sp2-person">
                <div className="sp2-person-top">
                  <div>
                    <button type="button" className="sp2-name" onClick={() => onPerson(p.agentId)}>{p.name}</button>
                    <span className="crm-sub">{p.manager ? 'Money manager' : p.role ?? ''}</span>
                  </div>
                  {p.balance.net > 0 ? <Pill tone={p.manager ? 'info' : 'warn'}>Holds {rs(p.balance.holds)}</Pill>
                    : p.balance.net < 0 ? <Pill tone="bad">We owe {rs(p.balance.owed)}</Pill> : <Pill tone="ok">Settled</Pill>}
                </div>
                <div className="sp2-person-nums">
                  <span>Given<strong>{rs(got)}</strong></span>
                  <span>Spent<strong>{rs(p.balance.spent)}</strong></span>
                  <span>Waiting<strong>{p.balance.pending ? rs(p.balance.pending) : '—'}</strong></span>
                </div>
                {(p.balance.handedOut ?? 0) > 0 && <span className="crm-sub">Handed on to the team: {rs(p.balance.handedOut)}</span>}
                <div className="sp2-person-act">
                  {editable && p.balance.net < 0 && <button type="button" className="crm-btn is-sm" onClick={() => onMove({ agentId: p.agentId, kind: 'given', amount: p.balance.owed })}>Settle {rs(p.balance.owed)}</button>}
                  {editable && p.balance.net > 0 && !p.manager && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onMove({ agentId: p.agentId, kind: 'returned', amount: p.balance.holds })}>Take back</button>}
                  {editable && p.agentId !== data.me.agentId && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onMove({ agentId: p.agentId, kind: 'given' })}>Give money</button>}
                  <button type="button" className="wa-link" onClick={() => onPerson(p.agentId)}>Passbook</button>
                </div>
              </article>
            );
          })}
        </div>
      )}
    </div>
  );
}
