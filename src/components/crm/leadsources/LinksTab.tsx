'use client';

import { useState } from 'react';
import { Copy, Pause, Pencil, Play, Plus, QrCode, Search } from 'lucide-react';
import { Empty, rupees } from '@/components/crm/ui';
import { badgeOf, GROUPS, KIND_SHORT, statusOf, usesOf, type LinkItem, type LinksRes } from './shared';

const SHOW = [{ key: 'active', label: 'Active' }, { key: 'unused', label: 'No leads yet' }, { key: 'paused', label: 'Paused' }, { key: 'all', label: 'All' }] as const;
type Show = typeof SHOW[number]['key'];

/**
 * The work list: every piece of content and place, filtered by channel and status, with its links one click away.
 * Picking an item opens its panel: numbers, each link with where it goes, the message people send, and how to test it.
 */
export function LinksTab({ data, editable, selected, onSelect, copy, onQr, onEdit, onToggle, onAdd }: {
  data: LinksRes; editable: boolean; selected: string | null; onSelect: (id: string) => void;
  copy: (text: string, what: string) => Promise<void>; onQr: (l: LinkItem) => void; onEdit: (l: LinkItem) => void;
  onToggle: (l: LinkItem) => void; onAdd: () => void;
}) {
  const [group, setGroup] = useState('all');
  const [show, setShow] = useState<Show>('active');
  const [q, setQ] = useState('');

  const term = q.trim().toLowerCase();
  const byShow = (l: LinkItem) => show === 'all' || (show === 'paused' ? !l.isActive : show === 'unused' ? l.isActive && l.leads === 0 : l.isActive);
  const bySearch = (l: LinkItem) => !term || l.name.toLowerCase().includes(term) || l.code.toLowerCase().includes(term) || (l.topic ?? '').toLowerCase().includes(term);
  const base = data.items.filter((l) => byShow(l) && bySearch(l));
  const g = GROUPS.find((x) => x.key === group) ?? GROUPS[0];
  const rows = base.filter(g.test).sort((a, b) => Number(b.isActive) - Number(a.isActive) || b.came - a.came || b.leads - a.leads || a.name.localeCompare(b.name));
  const current = data.items.find((l) => l.id === selected) ?? rows[0] ?? null;
  const channelLabel = (code: string) => data.channels.find((c) => c.code === code)?.label ?? code;

  if (data.items.length === 0) {
    return (
      <section className="crm-card">
        <Empty title="No content or places yet">
          <span className="crm-sub">Start with your Instagram bio, Facebook page button and Google Business Profile. Each gets its own WhatsApp link, so every lead it brings is credited.</span>
          {editable && <button type="button" className="crm-btn" style={{ marginTop: 12 }} onClick={onAdd}><Plus size={16} aria-hidden /> Add a source</button>}
        </Empty>
      </section>
    );
  }

  return (
    <>
      <div className="lsw-tools">
        <label className="lsw-search">
          <Search size={16} aria-hidden />
          <span className="lsw-sr">Search content and links</span>
          <input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search by name, code or topic" />
        </label>
        <div className="crm-chips" role="group" aria-label="Channel">
          {GROUPS.map((x) => {
            const n = base.filter(x.test).length;
            if (x.key !== 'all' && n === 0 && group !== x.key) return null;
            return <button key={x.key} type="button" className="crm-chip" aria-pressed={group === x.key} onClick={() => setGroup(x.key)}>{x.label} <span className="lsw-chip-n">{n}</span></button>;
          })}
        </div>
        <label className="lsw-show">Show
          <select className="crm-select" value={show} onChange={(e) => setShow(e.target.value as Show)}>
            {SHOW.map((s) => <option key={s.key} value={s.key}>{s.label}</option>)}
          </select>
        </label>
      </div>

      <div className="lsw-split">
        <section className="crm-card is-flush lsw-list" aria-label="Content and links">
          <div className="lsw-head" aria-hidden="true"><span>Content or place</span><span>Leads</span><span>Came</span><span>Per patient</span><span /></div>
          {rows.length === 0 ? <Empty title="Nothing matches"><span className="crm-sub">Try another channel, or Show: All.</span></Empty> : (
            <ul className="lsw-rows">
              {rows.map((l) => {
                const b = badgeOf(l), s = statusOf(l);
                const on = current?.id === l.id;
                return (
                  <li key={l.id} className={`lsw-row${on ? ' is-on' : ''}${l.isActive ? '' : ' is-paused'}`}>
                    <button type="button" className="lsw-pick" aria-pressed={on} onClick={() => onSelect(l.id)}>
                      <span className={`lsw-badge is-${b.tone}`} aria-hidden="true">{b.text}</span>
                      <span className="lsw-name">
                        <strong>{l.name}</strong>
                        <span className="lsw-meta"><code className="ls-code">{l.code}</code> {KIND_SHORT[l.kind] ?? l.kind} · {channelLabel(l.channel)}{l.topic ? ` · ${l.topic}` : ''} <span className={`lsw-status is-${s.tone}`}>{s.label}</span></span>
                      </span>
                      <span className="lsw-num" aria-label={`${l.leads} leads`}>{l.leads}</span>
                      <span className="lsw-num" aria-label={`${l.came} came`}>{l.came}</span>
                      <span className="lsw-num is-cost">{l.cost && l.came ? rupees(Math.round(l.cost / l.came)) : l.cost ? '–' : 'no cost'}</span>
                    </button>
                    {l.links.whatsapp && (
                      <button type="button" className="crm-btn is-secondary is-sm lsw-quick" onClick={() => void copy(l.links.whatsapp!, 'WhatsApp link')} aria-label={`Copy WhatsApp link for ${l.name}`}>
                        <Copy size={14} aria-hidden /><span>Copy link</span>
                      </button>
                    )}
                  </li>
                );
              })}
            </ul>
          )}
          <p className="crm-sub lsw-foot">Leads and patients count from the day each was added. For a chosen period, see Overview.</p>
        </section>

        {current && (
          <aside className="crm-card lsw-detail" aria-labelledby="lsw-detail-h">
            <div className="lsw-detail-top">
              <div>
                <h2 id="lsw-detail-h" className="crm-h2">{current.name}</h2>
                <span className="lsw-meta"><code className="ls-code">{current.code}</code> {KIND_SHORT[current.kind] ?? current.kind} · {channelLabel(current.channel)}{current.hoarding ? ` · ${current.hoarding}` : ''}</span>
              </div>
              {editable && (
                <span className="lsw-icons">
                  <button type="button" className="crm-btn is-ghost is-sm" aria-label={`Edit ${current.name}`} onClick={() => onEdit(current)}><Pencil size={15} /></button>
                  <button type="button" className="crm-btn is-ghost is-sm" aria-label={current.isActive ? `Pause ${current.name}` : `Restart ${current.name}`} onClick={() => onToggle(current)}>{current.isActive ? <Pause size={15} /> : <Play size={15} />}</button>
                </span>
              )}
            </div>
            <div className="lsw-stats">
              <span>Leads<strong>{current.leads}</strong></span>
              <span>Came<strong>{current.came}</strong></span>
              <span>Per patient<strong>{current.cost && current.came ? rupees(Math.round(current.cost / current.came)) : '–'}</strong></span>
            </div>
            {!current.isActive && <p className="crm-sub" style={{ margin: 0 }}>Paused. Old QR codes and links still credit leads to it.</p>}

            <div className="lsw-uses">
              <h3>Links to use</h3>
              {usesOf(current).length === 0 ? <span className="crm-sub">Add the WhatsApp number in WhatsApp → Account setup to get links.</span> : usesOf(current).map((u) => (
                <div key={u.key} className="lsw-use">
                  <span><strong>{u.label}</strong><small>{u.hint}</small></span>
                  {u.qr
                    ? <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onQr(current)}><QrCode size={14} aria-hidden /> Open</button>
                    : <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(u.value!, u.label)} title={u.value ?? undefined}><Copy size={14} aria-hidden /> Copy</button>}
                </div>
              ))}
            </div>

            {current.links.whatsapp && (
              <div className="lsw-msg">
                <h3>What people send</h3>
                <p className="lsw-bubble">{current.links.message}</p>
                <small className="crm-sub">The code at the end is how NexMarket knows where they came from.</small>
              </div>
            )}

            <div className="lsw-test">
              <h3>Test it</h3>
              <ol>
                <li>Open the WhatsApp link on your phone and send the message.</li>
                <li>Leads inbox shows it with “Came from: {current.name}”.</li>
                <li>Leads here goes up by one within a minute.</li>
              </ol>
            </div>
            {current.note && <p className="crm-sub" style={{ margin: 0 }}>Note: {current.note}</p>}
          </aside>
        )}
      </div>
    </>
  );
}
