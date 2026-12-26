'use client';

import { useState } from 'react';
import { KeyRound, MapPinned } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { Modal, Pill, friendlyError, useLoader } from '@/components/crm/ui';
import { when } from './shared';
import { doc } from '@/lib/crm/access';

interface MapPoint { town: string; keyword: string; rank?: number | null; results: number; top3: string[]; error?: string | null }
interface Competitor { name: string; category?: string | null; rating?: number | null; reviews?: number | null; seen: number; best: number; average: number; isDoctor: boolean }
interface MapRun { at: string; provider: string; calls: number; points: MapPoint[]; competitors: Competitor[] }
interface Links { at: string; backlinks?: number | null; referringDomains?: number | null; rank?: number | null; topDomains: { domain: string; backlinks: number }[]; error?: string | null }
export interface MapsData {
  provider: 'none' | 'places' | 'dataforseo'; ready: boolean; hasPlacesKey: boolean; hasDfs: boolean; linksOn: boolean; callsPerRun: number; towns: string[]; words: string[];
  latest?: MapRun | null; previous?: MapRun | null; drops: string[]; links?: Links | null; linksHistory: { at: string; backlinks?: number | null; referringDomains?: number | null }[];
}

const PROVIDER: Record<string, string> = { none: 'Off', places: 'Google Places API (approximate)', dataforseo: 'DataForSEO (Google Maps as seen from each town)' };
const placeClass = (r?: number | null) => (r == null ? 'seo-bad-text' : r <= 3 ? 'seo-p1' : r <= 10 ? 'seo-p2' : 'seo-p3');

function Settings({ data, onClose, onSaved, toast }: { data: MapsData; onClose: () => void; onSaved: () => void; toast: (m: string) => void }) {
  const [provider, setProvider] = useState(data.provider);
  const [placesKey, setPlacesKey] = useState('');
  const [login, setLogin] = useState('');
  const [password, setPassword] = useState('');
  const [words, setWords] = useState(data.words.join('\n'));
  const [linksOn, setLinksOn] = useState(data.linksOn);
  const [busy, setBusy] = useState(false);
  const save = async () => {
    setBusy(true);
    try {
      await crm.put('/api/v1/seo/maps/settings', {
        provider, words: words.split('\n').map((w) => w.trim()).filter(Boolean),
        placesKey: placesKey || null, dfsLogin: login || null, dfsPassword: password || null, linksOn: provider === 'dataforseo' && linksOn,
      });
      toast('Saved. Keys are stored encrypted and never shown again.'); onSaved(); onClose();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <Modal title="Map position: paid data settings" onClose={onClose}>
      <div className="seo-form">
        <label className="seo-field"><span>Provider</span>
          <select className="crm-input" value={provider} onChange={(e) => setProvider(e.target.value as MapsData['provider'])}>
            {Object.entries(PROVIDER).map(([k, l]) => <option key={k} value={k}>{l}</option>)}
          </select>
        </label>
        {provider === 'places' && (
          <label className="seo-field"><span>Google Places API key {data.hasPlacesKey ? '(one is saved; type only to replace it)' : ''}</span>
            <input className="crm-input" type="password" autoComplete="off" value={placesKey} onChange={(e) => setPlacesKey(e.target.value)} /></label>
        )}
        {provider === 'dataforseo' && <>
          <label className="seo-field"><span>DataForSEO login {data.hasDfs ? '(saved; type only to replace it)' : ''}</span>
            <input className="crm-input" autoComplete="off" value={login} onChange={(e) => setLogin(e.target.value)} /></label>
          <label className="seo-field"><span>DataForSEO API password</span>
            <input className="crm-input" type="password" autoComplete="off" value={password} onChange={(e) => setPassword(e.target.value)} /></label>
          <label className="seo-check"><input type="checkbox" checked={linksOn} onChange={(e) => setLinksOn(e.target.checked)} /> Also fetch links data (DataForSEO&apos;s Backlinks plan has a monthly minimum; leave off unless you take that plan)</label>
        </>}
        <label className="seo-field"><span>Searches to check from each town (one per line, up to 5)</span>
          <textarea className="crm-textarea" rows={3} value={words} onChange={(e) => setWords(e.target.value)} /></label>
        <p className="crm-sub" style={{ margin: 0 }}>
          Each check makes one paid call per town and search ({data.towns.length} towns). It runs every Monday and when someone presses Check, at most every 6 hours.
          Google Places gives the nearby results for the search, close to but not the same as the map a person sees; DataForSEO gives the map as seen from the town and also supplies links data (a separate DataForSEO plan). Check each provider&apos;s current prices before turning it on.
        </p>
      </div>
      <div style={{ display: 'flex', gap: 8, justifyContent: 'flex-end', marginTop: 12 }}>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button>
        <button type="button" className="crm-btn" disabled={busy} onClick={() => void save()}>{busy ? 'Saving…' : 'Save'}</button>
      </div>
    </Modal>
  );
}

/** Ranks → map position by town and the listings around the doctor's. Off until an admin turns on a paid provider. */
export function SeoMapCard({ editable, isAdmin, toast }: { editable: boolean; isAdmin: boolean; toast: (m: string) => void }) {
  const { data, reload } = useLoader(() => crm.get<MapsData>('/api/v1/seo/maps'), []);
  const [settings, setSettings] = useState(false);
  const [busy, setBusy] = useState(false);
  if (!data) return null;
  const run = data.latest;
  const prevRank = (p: MapPoint) => data.previous?.points.find((x) => x.town === p.town && x.keyword === p.keyword)?.rank;

  const check = async () => {
    setBusy(true);
    try { const r = await crm.post<{ calls: number }>('/api/v1/seo/maps/check'); toast(`Map check started (${r.calls} paid calls). Refresh in a few minutes.`); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  return (
    <section className="crm-card ws-card" aria-label="Map position by town">
      <div className="ws-card-head">
        <h2 className="ws-h2"><MapPinned size={17} aria-hidden /> Map position by town <span className="crm-sub">{run ? `checked ${when(run.at)}` : ''}</span></h2>
        <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
          {data.ready && editable && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void check()}>{busy ? 'Starting…' : `Check now (${data.callsPerRun} paid calls)`}</button>}
          {data.ready && <button type="button" className="ws-link" onClick={() => void reload()}>Refresh</button>}
          {isAdmin && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setSettings(true)}><KeyRound size={14} aria-hidden /> {data.ready ? PROVIDER[data.provider] : 'Turn on (paid)'}</button>}
        </div>
      </div>
      {!data.ready && (
        <p className="crm-sub" style={{ margin: 0 }}>
          Off. This shows where {doc()} appears on Google Maps when people in {data.towns.slice(0, 5).join(', ')} and other towns search “{data.words.join('”, “')}”, and which listings show above. It needs a paid data service; nothing is charged until an admin chooses one and saves its key.
        </p>
      )}
      {data.drops.length > 0 && <ul className="seo-alerts">{data.drops.map((d) => <li key={d}><Pill tone="bad">Drop</Pill> {d}</li>)}</ul>}
      {run && (
        <div className="crm-table-wrap"><table className="crm-table">
          <thead><tr><th>Town</th>{data.words.map((w) => <th key={w}>“{w}”</th>)}<th>Shown first</th></tr></thead>
          <tbody>{data.towns.map((town) => {
            const pts = data.words.map((w) => run.points.find((p) => p.town === town && p.keyword === w));
            return (
              <tr key={town}>
                <td><strong>{town}</strong></td>
                {pts.map((p, i) => (
                  <td key={i} className="ws-num">
                    {!p ? '–' : p.error ? <span className="crm-sub" title={p.error}>error</span> : <>
                      <span className={placeClass(p.rank)}>{p.rank ?? `not in top ${p.results || 20}`}</span>
                      {(() => { const b = prevRank(p); return b != null && p.rank != null && b !== p.rank ? <span className={p.rank < b ? 'ws-up' : 'ws-down'}> {p.rank < b ? '▲' : '▼'}{Math.abs(b - p.rank)}</span> : null; })()}
                    </>}
                  </td>
                ))}
                <td className="crm-sub seo-searches">{pts.find((p) => p && p.top3.length)?.top3.join(' · ') || '–'}</td>
              </tr>
            );
          })}</tbody>
        </table></div>
      )}
      {run && run.competitors.length > 0 && <>
        <h3 className="ws-h2" style={{ fontSize: 15 }}>Listings that show near {doc()}&apos;s</h3>
        <div className="crm-table-wrap"><table className="crm-table">
          <thead><tr><th>Listing</th><th>Category</th><th>Rating</th><th>Reviews</th><th>Average place</th><th>Best</th><th>Shown in</th></tr></thead>
          <tbody>{run.competitors.map((c) => (
            <tr key={c.name} className={c.isDoctor ? 'seo-me' : ''}>
              <td>{c.isDoctor ? <strong>{c.name} ({doc()})</strong> : c.name}</td><td className="crm-sub">{c.category ?? '–'}</td>
              <td className="ws-num">{c.rating?.toFixed(1) ?? '–'}</td><td className="ws-num">{c.reviews ?? '–'}</td>
              <td className="ws-num">{c.average}</td><td className="ws-num">{c.best}</td><td className="ws-num">{c.seen} of {run.points.length}</td>
            </tr>
          ))}</tbody>
        </table></div>
        <p className="crm-sub" style={{ margin: 0 }}>For comparison only: what makes a listing show higher is its category, distance, reviews and how complete it is. Never copy another doctor&apos;s text or compare doctors in public posts (NMC).</p>
      </>}
      {settings && <Settings data={data} onClose={() => setSettings(false)} onSaved={() => void reload()} toast={toast} />}
    </section>
  );
}

/** Authority → links to the website from DataForSEO (paid), when it is turned on. */
export function SeoLinksCard() {
  const { data } = useLoader(() => crm.get<MapsData>('/api/v1/seo/maps'), []);
  if (!data) return null;
  const l = data.links;
  return (
    <section className="crm-card ws-card" aria-label="Links to the website">
      <h2 className="ws-h2">Links to the website (full data) <span className="crm-sub">{l ? `checked ${when(l.at)}` : ''}</span></h2>
      {!l ? (
        <p className="crm-sub" style={{ margin: 0 }}>
          {data.linksOn ? 'Not checked yet; it runs with the Monday map check.' : `Off. Full links data comes from DataForSEO's Backlinks plan (paid, monthly minimum), turned on in Ranks → Map position. Until then, the monthly check above finds pages naming ${doc()} for free.`}
        </p>
      ) : l.error ? <p className="ws-warn">{l.error}</p> : <>
        <div className="seo-figs">
          <div><strong>{l.referringDomains?.toLocaleString('en-IN') ?? '–'}</strong><span>sites linking to it</span></div>
          <div><strong>{l.backlinks?.toLocaleString('en-IN') ?? '–'}</strong><span>links in all</span></div>
          {data.linksHistory.length > 1 && <div><strong>{data.linksHistory[1].referringDomains ?? '–'}</strong><span>sites at the check before</span></div>}
        </div>
        {l.topDomains.length > 0 && <p className="crm-sub" style={{ margin: 0 }}>Top linking sites: {l.topDomains.slice(0, 15).map((d) => `${d.domain} (${d.backlinks})`).join(' · ')}</p>}
      </>}
    </section>
  );
}
