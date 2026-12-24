'use client';

import { useEffect, useState } from 'react';
import { Copy, Gamepad2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { copyText } from '@/components/crm/ui';
import { dayText } from './shared';

type Day = { day: string; opened: number; played: number; finished: number; whatsapp: number };
type Game = Omit<Day, 'day'> & { path: string; byDay: Day[] };

const NAMES: Record<string, string> = { '/g/sehat': 'सेहत का पेनल्टी शूटआउट (urology quiz)' };

/** The QR health games: how many people opened, played, finished and tapped WhatsApp in the last 30 days. */
export function GamesCard() {
  const [d, setD] = useState<{ from: string; games: Game[] } | null>(null);
  useEffect(() => { crm.get<{ from: string; games: Game[] }>('/api/v1/website/games?days=30').then(setD).catch(() => setD(null)); }, []);
  const origin = typeof window !== 'undefined' ? window.location.origin : '';
  const games: Game[] = d?.games.length ? d.games : [{ path: '/g/sehat', opened: 0, played: 0, finished: 0, whatsapp: 0, byDay: [] }];
  return (
    <section className="crm-card ws-card">
      <h2 className="ws-h2"><Gamepad2 size={17} aria-hidden /> QR health games</h2>
      <p className="crm-sub" style={{ margin: 0 }}>People scan the poster and play without signing in. Counted per day only, with no names or numbers{d ? `, since ${dayText(d.from)}` : ''}. Make games, QR codes per place and full results on the <a href="/admin/games">QR health games</a> page.</p>
      <div className="crm-table-wrap"><table className="crm-table">
        <thead><tr><th>Game</th><th>Opened</th><th>Played</th><th>Finished</th><th>Tapped WhatsApp</th><th>Link</th></tr></thead>
        <tbody>{games.map((g) => (
          <tr key={g.path}>
            <td>{NAMES[g.path] ?? g.path}</td><td>{g.opened}</td><td>{g.played}</td><td>{g.finished}</td><td>{g.whatsapp}</td>
            <td><button type="button" className="crm-btn is-secondary is-sm" onClick={() => copyText(`${origin}${g.path}`)}><Copy size={13} aria-hidden /> Copy link</button></td>
          </tr>
        ))}</tbody>
      </table></div>
    </section>
  );
}
