'use client';

import { useEffect, useMemo, useRef, useState } from 'react';
import Link from 'next/link';
import { Building2, ChevronDown, LayoutGrid, Plus } from 'lucide-react';
import { kindLabel, switchCentre, useChain } from '@/lib/crm/chain';
import { friendlyError } from '@/components/crm/ui';

/**
 * The centre switcher in the top bar: the centre you are in, and every other centre of the chain you may open.
 * Hidden for people with one centre and no way to add one.
 */
export function CentreSwitcher({ compact = false }: { compact?: boolean }) {
  const chain = useChain();
  const [open, setOpen] = useState(false);
  const [q, setQ] = useState('');
  const [busy, setBusy] = useState<string | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const box = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => { if (box.current && !box.current.contains(e.target as Node)) setOpen(false); };
    const key = (e: KeyboardEvent) => { if (e.key === 'Escape') setOpen(false); };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', key);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', key); };
  }, [open]);

  const list = useMemo(() => {
    const all = chain?.centres ?? [];
    const t = q.trim().toLowerCase();
    return t ? all.filter((c) => `${c.name} ${c.town ?? ''}`.toLowerCase().includes(t)) : all;
  }, [chain, q]);

  // One centre: nothing to switch to; adding the first centre starts from Settings → All centres.
  if (!chain || chain.centres.length < 2) return null;
  const here = chain.centres.find((c) => c.current);

  const go = async (key: string) => {
    setBusy(key); setErr(null);
    try { await switchCentre(key); } catch (e) { setErr(friendlyError(e)); setBusy(null); }
  };

  return (
    <div className="cs" ref={box}>
      <button type="button" className={`cs-btn${compact ? ' is-compact' : ''}`} aria-haspopup="listbox" aria-expanded={open} onClick={() => setOpen((o) => !o)}
        title={`Switch centre (now: ${here?.name ?? 'this centre'})`}>
        <Building2 size={compact ? 18 : 18} aria-hidden />
        <span className={compact ? 'sr-only' : 'cs-btn-text'}>
          <strong>{here?.name ?? 'This centre'}</strong>
          {!compact && <small>{[kindLabel(here?.kinds), here?.town].filter(Boolean).join(' · ')}</small>}
        </span>
        <ChevronDown size={16} aria-hidden />
      </button>
      {open && (
        <div className="cs-pop">
          {chain.centres.length > 4 && (
            <label className="cs-find">Find a centre
              <input className="crm-input" type="search" value={q} placeholder="Name or town" onChange={(e) => setQ(e.target.value)} autoFocus />
            </label>
          )}
          {chain.chain && <span className="cs-group">{chain.chain.name} · {chain.centres.length} centre{chain.centres.length === 1 ? '' : 's'}</span>}
          <ul role="listbox" aria-label="Centres" className="cs-list">
            {list.map((c) => (
              <li key={c.key}>
                <button type="button" role="option" aria-selected={c.current} className="cs-item" disabled={c.current || c.status !== 'active' || !!busy}
                  onClick={() => void go(c.key)}>
                  <span className={`cs-badge is-${(c.kinds ?? 'hospital').split(',')[0]}`} aria-hidden>{kindLabel(c.kinds).charAt(0)}</span>
                  <span className="cs-item-text">
                    <strong>{c.name}</strong>
                    <small>{[kindLabel(c.kinds), c.town, c.headOffice ? 'head office' : null].filter(Boolean).join(' · ')}</small>
                  </span>
                  {c.current ? <span className="cs-tag is-here">You are here</span>
                    : c.status !== 'active' ? <span className="cs-tag">Setting up</span>
                      : busy === c.key ? <span className="cs-tag">Opening…</span> : null}
                </button>
              </li>
            ))}
            {list.length === 0 && <li className="cs-empty">No centre matches.</li>}
          </ul>
          {err && <p className="crm-error" role="alert" style={{ margin: '6px 4px' }}>{err}</p>}
          <div className="cs-foot">
            {chain.chainAdmin && chain.centres.length > 1 && <Link href="/admin/chain" className="cs-link" onClick={() => setOpen(false)}><LayoutGrid size={16} aria-hidden /> All centres</Link>}
            {chain.canAddCentre && <Link href="/admin/chain/new" className="cs-link" onClick={() => setOpen(false)}><Plus size={16} aria-hidden /> New centre</Link>}
          </div>
        </div>
      )}
    </div>
  );
}
