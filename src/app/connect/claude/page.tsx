'use client';

import { Suspense, useCallback, useEffect, useState } from 'react';
import { useSearchParams } from 'next/navigation';
import NexMarketLogo from '@/components/NexMarketLogo';
import { crm } from '@/lib/sync/api-client';

interface Ask { client: string; returnsTo: string; name: string; role: string; org: string; canConnect: boolean }
interface Connection { id: string; name?: string | null; connectedAt: string; lastUsedAt?: string | null }

const when = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit', timeZone: 'Asia/Kolkata' });

/** The status and message of an API error ("API … → 401: {…}"). */
function failure(e: unknown): { status: number; message: string } {
  const raw = e instanceof Error ? e.message : '';
  // "API … → 401: {json}" from a POST, or just "API GET … → 401" from a GET.
  const m = raw.match(/→ (\d{3})(?::\s*([\s\S]*))?$/);
  if (!m) return { status: 0, message: 'Can’t reach NexMarket. Check the internet connection and try again.' };
  const status = Number(m[1]);
  let message = '';
  try { message = (JSON.parse(m[2] ?? '') as { message?: string }).message ?? ''; } catch { message = ''; }
  if (!message && status === 400) message = 'This link has expired. In Claude, press Connect again.';
  return { status, message: message || 'Something went wrong. Please try again.' };
}

const CAN = [
  'Read and reply to WhatsApp, Facebook and Instagram messages',
  'Work the leads inbox: statuses, owners and notes',
  'Read Google reviews and Search data, and reply to reviews',
  'Draft website pages and send them for approval',
  'See Meta ad results, and pause campaigns or change budgets',
  'Add cards to the team’s work board',
];

// Claude's request, kept for 15 minutes on this browser: it survives signing in first, a new tab or the page being opened again.
const SAVED = 'nx.claudeReq';
function savedReq(fromLink: string): string {
  try {
    if (fromLink) { localStorage.setItem(SAVED, JSON.stringify({ req: fromLink, at: Date.now() })); return fromLink; }
    const s = JSON.parse(localStorage.getItem(SAVED) ?? 'null') as { req: string; at: number } | null;
    return s && Date.now() - s.at < 15 * 60e3 ? s.req : '';
  } catch { return fromLink; }
}
function forget() { try { localStorage.removeItem(SAVED); } catch { /* storage off */ } }

function Allow() {
  const fromLink = useSearchParams().get('req') ?? '';
  const [req] = useState(() => (typeof window === 'undefined' ? fromLink : savedReq(fromLink)));
  const [ask, setAsk] = useState<Ask | null>(null);
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const [list, setList] = useState<Connection[]>([]);

  const loadList = useCallback(async () => {
    try { setList(await crm.get<Connection[]>('/api/v1/connect/claude/connections')); } catch { /* the list is extra */ }
  }, []);

  useEffect(() => {
    let off = false;
    (async () => {
      if (!req) {
        // Lets an admin's trace show that this page opened without Claude's request.
        crm.get('/api/v1/connect/claude/request?req=').catch(() => undefined);
        setError('Nothing to connect right now. In Claude, open Settings → Connectors → NexMarket and press Connect; Claude opens this page with its request.'); void loadList(); return;
      }
      try {
        const a = await crm.get<Ask>(`/api/v1/connect/claude/request?req=${encodeURIComponent(req)}`);
        if (!off) { setAsk(a); void loadList(); }
      } catch (e) {
        const f = failure(e);
        if (f.status === 401) {
          // Not signed in here yet: sign in, then come straight back.
          try { sessionStorage.setItem('nx.next', '/connect/claude'); } catch { /* storage off */ }
          window.location.href = '/login?next=claude';
          return;
        }
        if (!off) { if (f.status === 400) forget(); setError(f.message); }
      }
    })();
    return () => { off = true; };
  }, [req, loadList]);

  const answer = async (allow: boolean) => {
    setBusy(true);
    try {
      const r = await crm.post<{ redirect: string }>('/api/v1/connect/claude/approve', { req, allow });
      forget();
      window.location.href = r.redirect;
    } catch (e) { setError(failure(e).message); setBusy(false); }
  };

  const disconnect = async (c: Connection) => {
    if (!window.confirm(`Disconnect ${c.name ?? 'Claude'}? It stops working in NexMarket straight away.`)) return;
    try { await crm.post(`/api/v1/connect/claude/connections/${c.id}/disconnect`); await loadList(); } catch (e) { setError(failure(e).message); }
  };

  return (
    <main style={{ minHeight: '100vh', display: 'grid', placeItems: 'center', background: '#f8fafc', padding: '24px 16px' }}>
      <div style={{ width: '100%', maxWidth: 460, display: 'flex', flexDirection: 'column', gap: 16 }}>
        <div style={{ display: 'flex', alignItems: 'center', gap: 10, justifyContent: 'center' }}>
          <NexMarketLogo size={36} />
          <strong style={{ fontSize: 22, color: '#0f172a', letterSpacing: '-0.02em' }}>NexMarket</strong>
        </div>

        <section style={{ background: '#fff', border: '1px solid #e2e8f0', borderRadius: 16, padding: '24px 22px', boxShadow: '0 12px 32px -16px rgba(15,23,42,.18)' }}>
          {error ? (
            <>
              <h1 style={{ fontSize: 19, margin: '0 0 8px', color: '#0f172a' }}>Can’t connect Claude</h1>
              <p style={{ margin: 0, color: '#475569', lineHeight: 1.55 }}>{error}</p>
            </>
          ) : !ask ? (
            <p style={{ margin: 0, color: '#64748b' }}>Checking…</p>
          ) : (
            <>
              <h1 style={{ fontSize: 19, margin: '0 0 6px', color: '#0f172a', lineHeight: 1.35 }}>
                Let {ask.client} work in NexMarket as you?
              </h1>
              <p style={{ margin: '0 0 14px', color: '#475569', lineHeight: 1.55 }}>
                Signed in as <strong>{ask.name}</strong> ({ask.role}) at {ask.org}. Claude gets the same access you have,
                and everything it does is in the activity log under your name.
              </p>
              <ul style={{ margin: '0 0 14px', paddingLeft: 18, color: '#334155', lineHeight: 1.7, fontSize: 14.5 }}>
                {CAN.map((c) => <li key={c}>{c}</li>)}
              </ul>
              <p style={{ margin: '0 0 18px', color: '#64748b', fontSize: 13.5, lineHeight: 1.55 }}>
                Claude asks you before it sends a message, replies to a review or changes an ad. You can disconnect it here
                at any time. After you allow it, you go back to <strong>{ask.returnsTo}</strong>.
              </p>
              {!ask.canConnect ? (
                <p style={{ margin: 0, color: '#b91c1c', fontSize: 14 }}>Only people who use the CRM can connect Claude.</p>
              ) : (
                <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap' }}>
                  <button type="button" disabled={busy} onClick={() => void answer(true)}
                    style={{ flex: '1 1 160px', padding: '11px 16px', borderRadius: 10, border: 0, background: '#4f46e5', color: '#fff', fontWeight: 700, fontSize: 15, cursor: 'pointer' }}>
                    Allow
                  </button>
                  <button type="button" disabled={busy} onClick={() => void answer(false)}
                    style={{ flex: '1 1 120px', padding: '11px 16px', borderRadius: 10, border: '1px solid #cbd5e1', background: '#fff', color: '#0f172a', fontWeight: 600, fontSize: 15, cursor: 'pointer' }}>
                    Cancel
                  </button>
                </div>
              )}
            </>
          )}
        </section>

        {list.length > 0 && (
          <section style={{ background: '#fff', border: '1px solid #e2e8f0', borderRadius: 16, padding: '16px 18px' }}>
            <h2 style={{ fontSize: 15, margin: '0 0 8px', color: '#0f172a' }}>Your Claude connections</h2>
            <ul style={{ listStyle: 'none', margin: 0, padding: 0, display: 'flex', flexDirection: 'column', gap: 8 }}>
              {list.map((c) => (
                <li key={c.id} style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
                  <span style={{ flex: 1, fontSize: 14, color: '#334155' }}>
                    <strong>{c.name ?? 'Claude'}</strong>
                    <span style={{ display: 'block', color: '#64748b', fontSize: 12.5 }}>
                      Connected {when.format(new Date(c.connectedAt))}{c.lastUsedAt ? ` · last used ${when.format(new Date(c.lastUsedAt))}` : ''}
                    </span>
                  </span>
                  <button type="button" onClick={() => void disconnect(c)}
                    style={{ padding: '6px 12px', borderRadius: 8, border: '1px solid #fecaca', background: '#fff', color: '#b91c1c', fontWeight: 600, fontSize: 13, cursor: 'pointer' }}>
                    Disconnect
                  </button>
                </li>
              ))}
            </ul>
          </section>
        )}
      </div>
    </main>
  );
}

/** Claude's Allow page: Claude sends the person here to let it work in NexMarket as them. */
export default function ConnectClaudePage() {
  return <Suspense fallback={null}><Allow /></Suspense>;
}
