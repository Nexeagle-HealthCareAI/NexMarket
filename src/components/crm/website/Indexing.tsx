'use client';

import { useCallback, useEffect, useState } from 'react';
import { ExternalLink, RefreshCw, SearchCheck } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Pill, Skeleton, type Tone } from '@/components/crm/ui';
import { dayText, errText, when } from './shared';

type State = 'indexed' | 'not_indexed' | 'hidden' | 'should_hide' | 'error';
interface IndexItem {
  path: string; url: string; state: State; reason: string; coverage?: string | null; lastCrawl?: string | null;
  googleCanonical?: string | null; userCanonical?: string | null; inSitemap: boolean; checkedAt: string;
  itemId?: string | null; title?: string | null;
}
interface IndexData {
  checkedAt?: string | null; note?: string | null; running?: boolean;
  summary: { pages: number; indexed: number; notIndexed: number; shouldHide: number; errors: number; notInSitemap: number };
  items: IndexItem[];
}

const STATE: Record<State, { label: string; tone: Tone }> = {
  indexed: { label: 'In Google', tone: 'ok' },
  not_indexed: { label: 'Not in Google', tone: 'bad' },
  should_hide: { label: 'Should be hidden', tone: 'bad' },
  hidden: { label: 'Hidden, as it should be', tone: 'neutral' },
  error: { label: 'Not checked', tone: 'warn' },
};

/** Whether Google has indexed each live page (Search Console URL Inspection, checked daily), and what to do if not. */
export function IndexingCard({ onOpen }: { onOpen: (id: string) => void }) {
  const [d, setD] = useState<IndexData | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [all, setAll] = useState(false);
  const load = useCallback(() => { crm.get<IndexData>('/api/v1/website/indexing').then(setD).catch((e) => setErr(errText(e))); }, []);
  useEffect(() => { load(); }, [load]);
  // While every page is being checked in the background, reload every 15 seconds so results appear as they come.
  const running = !!d?.running;
  useEffect(() => {
    if (!running) return;
    const t = window.setInterval(load, 15000);
    return () => window.clearInterval(t);
  }, [running, load]);

  const check = async (paths?: string[]) => {
    setBusy(paths?.[0] ?? 'all'); setErr(null);
    try {
      if (paths) setD(await crm.post<IndexData>('/api/v1/website/indexing/check', { paths }));
      else {
        // Every page runs in the background (a few minutes); the answer only says it started.
        const r = await crm.post<{ running?: boolean; message?: string } & Partial<IndexData>>('/api/v1/website/indexing/check', {});
        if (r && 'items' in r && r.items) setD(r as IndexData);
        else setD((x) => (x ? { ...x, running: true, note: r?.message ?? x.note } : x));
      }
    }
    catch (e) { setErr(errText(e)); } finally { setBusy(null); }
  };

  if (!d && !err) return <Skeleton h={160} />;
  const problems = d?.items.filter((i) => i.state === 'not_indexed' || i.state === 'should_hide' || i.state === 'error') ?? [];
  const shown = all ? d?.items ?? [] : problems;
  const s = d?.summary;
  return (
    <section className="crm-card ws-card" aria-label="Indexing">
      <div className="ws-card-head">
        <h2 className="ws-h2"><SearchCheck size={17} aria-hidden /> Indexing in Google</h2>
        <button type="button" className="crm-btn is-secondary is-sm" disabled={!!busy || running} onClick={() => void check()}>
          <RefreshCw size={14} aria-hidden className={running ? 'an-spin' : ''} /> {busy === 'all' || running ? 'Checking every page…' : 'Check all now'}
        </button>
      </div>
      <p className="crm-sub" style={{ margin: 0 }}>
        Search Console checks each live page once a day. A page that isn&apos;t in Google can&apos;t be found, however good it is.
        {d?.checkedAt ? <> Last checked {when(d.checkedAt)}.</> : ' Not checked yet: press Check all now.'}
      </p>
      {err && <ErrorBox message={err} />}
      {d?.note && <div className="ws-banner">{d.note}</div>}
      {s && s.pages > 0 && (
        <dl className="ws-figs">
          <div><dt>In Google</dt><dd>{s.indexed} of {s.pages}</dd></div>
          <div><dt>Not in Google</dt><dd>{s.notIndexed}</dd></div>
          <div><dt>Missing from sitemap</dt><dd>{s.notInSitemap}</dd></div>
          {s.shouldHide > 0 && <div><dt>Should be hidden</dt><dd>{s.shouldHide}</dd></div>}
          {s.errors > 0 && <div><dt>Not checked</dt><dd>{s.errors}</dd></div>}
        </dl>
      )}
      {problems.length > 0 && (
        <div className="ws-banner">
          For a page not in Google: open Search Console → URL inspection, paste its address and press <strong>Request indexing</strong>. Only a person can do this; Google allows a few a day.
        </div>
      )}
      {d && d.items.length > 0 && (
        <>
          {shown.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Every page checked is in Google.</p> : (
            <ul className="ws-fixes">
              {shown.map((i) => (
                <li key={i.path} className={i.state === 'indexed' || i.state === 'hidden' ? '' : 'is-losing'}>
                  <div>
                    <Pill tone={STATE[i.state].tone}>{STATE[i.state].label}</Pill>{' '}
                    {i.itemId ? <button type="button" className="ws-title" onClick={() => onOpen(i.itemId!)}>{i.title}</button> : null}{' '}
                    <span className="ws-url">{i.path}</span>
                  </div>
                  <p>{i.reason}</p>
                  <p className="crm-sub" style={{ margin: 0 }}>
                    {i.lastCrawl ? <>Google last visited {dayText(i.lastCrawl.slice(0, 10))}. </> : 'Google hasn\'t visited it yet. '}
                    {!i.inSitemap && i.state !== 'hidden' && i.state !== 'should_hide' ? 'Not in the sitemap. ' : ''}
                    Checked {when(i.checkedAt)}.
                  </p>
                  <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                    <button type="button" className="ws-link" disabled={!!busy} onClick={() => void check([i.path])}>{busy === i.path ? 'Checking…' : 'Check again'}</button>
                    <a className="ws-link" href={i.url} target="_blank" rel="noreferrer">Open page <ExternalLink size={12} aria-hidden /></a>
                  </div>
                </li>
              ))}
            </ul>
          )}
          <button type="button" className="ws-link" onClick={() => setAll((x) => !x)}>{all ? 'Show only pages that need work' : `Show all ${d.items.length} pages`}</button>
        </>
      )}
    </section>
  );
}
