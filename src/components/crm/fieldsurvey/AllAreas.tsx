'use client';

import { useEffect, useMemo, useRef, useState } from 'react';
import Link from 'next/link';
import { History, List, Maximize2, Minimize2, Pause, PenLine, Play, Search, X } from 'lucide-react';
import * as maplibregl from '@/lib/geo/maplibre';
import 'maplibre-gl/dist/maplibre-gl.css';
import { getBasemapStyle } from '@/lib/geo/mapStyle';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, Skeleton, useLoader } from '@/components/crm/ui';
import { SATELLITE } from './FieldMap';
import { ZONE_COLORS } from './AreaDrawer';
import { cellRing, circleRing, outline, panchayatRings, rectRing, simplify, type Grid, type Ring } from './geo';
import { DrawPanel, PLAN_COLOR, PLAN_LABEL, PLANS, PlanBox, type DrawTool, type Plan } from './AreaPlan';

type State = 'active' | 'late' | 'done' | 'draft';
interface AreaPerson { agentId: string; name: string; status: string; lastSyncAt?: string | null; zoneName?: string | null; zone?: [number, number][] | null; zoneCoverage?: number | null; km: number }
interface Area {
  id: string; title: string; status: string; state: State; dueDate?: string | null; overdueDays: number; createdBy: string; closedAt?: string | null;
  area: [number, number][]; panchayat?: string | null; block?: string | null; district?: string | null; km2: number;
  coverage: number; squares: number; missing: number;
  assigned: number; started: number; submitted: number; notStartedDays?: number | null; needs: boolean;
  people: AreaPerson[];
  km: number; spots: number; outside: number; noPhoto: number; spotsByType: { type: string; count: number }[];
  lastAt?: string | null; lastBy?: string | null; quietDays?: number | null;
  plan?: Plan | null; coveredAt?: string | null; coveredBy?: string | null; nextCoverOn?: string | null; note?: string | null;
}
interface Live { agentId: string; name: string; lat: number; lng: number; at: string; survey?: string | null; moving: boolean }
interface MapRes {
  totals: { areas: number; active: number; late: number; done: number; draft: number; needs: number; covered: number; next: number; planned: number; due: number; km: number; mainKm: number; villageKm: number; spots: number; spotsByType: { type: string; count: number }[] };
  outToday: { name: string; survey?: string | null; since: string }[];
  live: Live[];
  areas: Area[];
  tracks: { surveyId: string; agentId: string; roadType?: string | null; main: boolean; points: [number, number][] }[];
  spots: { id: string; surveyId: string; type: string; name?: string | null; person: string; lat: number; lng: number; takenAt: string; inside: boolean }[];
  hoardings: { lat: number; lng: number; place: string; kind: string; status: string }[];
  people: { agentId: string; name: string }[];
}
interface Cover { grid: Grid | null; zones: { agentId: string; name: string; zoneName?: string | null; zone: [number, number][]; pct: number; missing: number; total: number }[] }
interface Replay {
  date: string; agent?: string | null; name?: string | null; km: number; days?: string[];
  people: { agentId: string; name: string; km: number }[];
  segments: { survey?: string | null; roadType?: string | null; main: boolean; points: [number, number, number][] }[];
  spots: { id: string; type: string; name?: string | null; lat: number; lng: number; at: string }[];
  stops: { lat: number; lng: number; from: number; to: number; minutes: number; kind: 'stop' | 'gap' }[];
}

const COLOR: Record<State, string> = { active: '#0a72d6', late: '#b42318', done: '#0b6b4a', draft: '#8a94a6' };
const LABEL: Record<State, string> = { active: 'Active', late: 'Overdue', done: 'Done', draft: 'Draft' };
const STATES: State[] = ['active', 'late', 'done', 'draft'];
const WHEN = [{ key: '', label: 'Any time' }, { key: '7', label: 'Last 7 days' }, { key: '30', label: 'Last 30 days' }, { key: '90', label: 'Last 3 months' }];
const LAYERS = [
  { key: 'routes', label: 'Routes walked' }, { key: 'spots', label: 'Spots' }, { key: 'squares', label: 'Walked and missed squares' },
  { key: 'live', label: 'Where people are now' }, { key: 'panchayats', label: 'Panchayat lines' }, { key: 'hoardings', label: 'Hoardings' },
] as const;
type Layer = (typeof LAYERS)[number]['key'];
type ColorBy = 'plan' | 'status' | 'person' | 'coverage';
type FC = GeoJSON.FeatureCollection;
const EMPTY: FC = { type: 'FeatureCollection', features: [] };

const ymd = (d: Date) => d.toISOString().slice(0, 10);
const ago = (iso?: string | null) => {
  if (!iso) return '';
  const m = Math.round((Date.now() - new Date(iso).getTime()) / 60000);
  if (m < 60) return `${Math.max(1, m)} min ago`;
  if (m < 60 * 24) return `${Math.round(m / 60)} h ago`;
  const d = Math.round(m / 1440);
  return d === 1 ? 'yesterday' : `${d} days ago`;
};
const day = (s?: string | null) => (s ? new Date(s.length === 10 ? `${s}T00:00:00` : s).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' }) : '');
const time = (s: string | number) => new Date(s).toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit' });
const order = (a: Area) => (a.plan === 'next' || a.plan === 'due' ? 0 : a.needs || a.state === 'late' ? 1 : a.state === 'active' ? 2 : a.state === 'draft' ? 3 : 4);
const planOf = (a: Area): Plan | 'none' => a.plan ?? 'none';
const place = (a: Area) => [a.panchayat, a.district].filter(Boolean).join(', ') || 'Place not known';
const coverColor = (p: number) => (p >= 60 ? '#0b6b4a' : p >= 25 ? '#d9822b' : '#b42318');
const istToday = () => new Date(Date.now() + 5.5 * 3600000).toISOString().slice(0, 10);

/** The short line under each area: what needs doing, else who walked last. */
function lastLine(a: Area): { text: string; warn: boolean } {
  if (a.state === 'late') return { text: a.quietDays != null ? `Overdue ${a.overdueDays} d · no walk for ${a.quietDays} d` : `Overdue ${a.overdueDays} days`, warn: true };
  if (a.state === 'draft') return { text: 'Not given out', warn: false };
  if (a.notStartedDays != null) return { text: a.assigned ? `Not started · given ${a.notStartedDays} d ago` : 'Nobody given yet', warn: a.notStartedDays >= 2 };
  if (a.state === 'done') return { text: a.closedAt ? `Closed ${day(a.closedAt)}` : 'Everyone submitted', warn: false };
  if (a.needs && a.quietDays != null) return { text: `No walk for ${a.quietDays} days`, warn: true };
  return { text: a.lastAt ? `${a.lastBy} · ${ago(a.lastAt)}` : 'Nothing walked yet', warn: false };
}

interface Found { kind: 'area' | 'spot' | 'panchayat'; id: string; label: string; sub: string; lng: number; lat: number; bounds?: [number, number, number, number] }

/**
 * Field mapping → All areas: every marked boundary on one map, with the routes walked, the squares walked and still
 * missing, where people are now, a list ordered by what needs attention, a card for the chosen area, a full-screen
 * mode, a search for places, and a replay of anyone's day.
 */
export function AllAreas({ onOpen, onNew, toast: toastIn }: { onOpen: (id: string) => void; onNew?: () => void; toast?: (m: string) => void }) {
  const toast = (m: string) => toastIn?.(m);
  const [agent, setAgent] = useState('');
  const [when, setWhen] = useState('');
  const [shown, setShown] = useState<State[]>([]);
  const [layers, setLayers] = useState<Record<Layer, boolean>>({ routes: true, spots: true, squares: true, live: true, panchayats: false, hoardings: false });
  const [colorBy, setColorBy] = useState<ColorBy>('plan');
  const [plans, setPlans] = useState<(Plan | 'none')[]>([]);
  // Drawing on the map: the shape so far, the tool, and (when changing an existing area's outline) which area.
  const [draw, setDraw] = useState<{ ring: Ring; tool: DrawTool; rectStart: [number, number] | null; radiusKm: number; picked: string[]; history: Ring[]; note: string | null; editId: string | null; editTitle: string | null } | null>(null);
  const [picked, setPicked] = useState<string | null>(null);
  const [full, setFull] = useState(false);
  const [drawer, setDrawer] = useState(true);
  const [sat, setSat] = useState(false);
  const [q, setQ] = useState('');
  const [pans, setPans] = useState<FC | null>(null);
  const [focus, setFocus] = useState<Found | null>(null);
  const [cover, setCover] = useState<Cover | null>(null);
  const [replayOn, setReplayOn] = useState(false);
  const [today] = useState(() => new Date());
  const qs = useMemo(() => {
    const sp = new URLSearchParams();
    if (agent) sp.set('agent', agent);
    if (when) sp.set('from', ymd(new Date(today.getTime() - Number(when) * 86400000)));
    return sp.toString();
  }, [agent, when, today]);
  const data = useLoader(() => crm.get<MapRes>(`/api/v1/field-surveys/map${qs ? `?${qs}` : ''}`), [qs]);
  const d = data.data;

  // Esc leaves full screen; the page behind doesn't scroll while it is open.
  useEffect(() => {
    if (!full) return;
    const k = (e: KeyboardEvent) => { if (e.key === 'Escape') setFull(false); };
    window.addEventListener('keydown', k);
    const prev = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => { window.removeEventListener('keydown', k); document.body.style.overflow = prev; };
  }, [full]);

  // Squares of the chosen area.
  useEffect(() => {
    let live = true;
    const t = setTimeout(() => {
      if (!picked || !layers.squares) { setCover(null); return; }
      crm.get<Cover>(`/api/v1/field-surveys/${picked}/coverage`).then((c) => { if (live) setCover(c); }).catch(() => { if (live) setCover(null); });
    }, 0);
    return () => { live = false; clearTimeout(t); };
  }, [picked, layers.squares, d]);

  // Panchayat borders for the search and for picking panchayats, fetched the first time either is used.
  useEffect(() => {
    if ((!q.trim() && draw?.tool !== 'pick') || pans) return;
    let live = true;
    void fetch('/data/panchayat-areas.geojson').then((r) => r.json()).then((fc: FC) => { if (live) setPans(fc); }).catch(() => undefined);
    return () => { live = false; };
  }, [q, pans, draw?.tool]);

  const areas = useMemo(() => (d?.areas ?? []).filter((a) => (!shown.length || shown.includes(a.state)) && (!plans.length || plans.includes(planOf(a))))
    .sort((a, b) => order(a) - order(b) || (a.dueDate ?? '9').localeCompare(b.dueDate ?? '9') || (b.lastAt ?? '').localeCompare(a.lastAt ?? '')), [d, shown, plans]);
  const ids = useMemo(() => new Set(areas.map((a) => a.id)), [areas]);
  const personColor = useMemo(() => new Map((d?.people ?? []).map((p, i) => [p.agentId, ZONE_COLORS[i % ZONE_COLORS.length]])), [d]);
  const found = useMemo<Found[]>(() => {
    const s = q.trim().toLowerCase();
    if (s.length < 2 || !d) return [];
    const out: Found[] = [];
    for (const a of d.areas) if (a.title.toLowerCase().includes(s) || place(a).toLowerCase().includes(s)) {
      const xs = a.area.map((c) => c[0]), ys = a.area.map((c) => c[1]);
      out.push({ kind: 'area', id: a.id, label: a.title, sub: `Area · ${place(a)}`, lng: xs[0] ?? 0, lat: ys[0] ?? 0, bounds: [Math.min(...xs), Math.min(...ys), Math.max(...xs), Math.max(...ys)] });
    }
    for (const sp of d.spots) if ((sp.name ?? '').toLowerCase().includes(s) || sp.type.toLowerCase().includes(s)) out.push({ kind: 'spot', id: sp.id, label: sp.name || sp.type, sub: `Spot · ${sp.type} · ${sp.person}`, lng: sp.lng, lat: sp.lat });
    for (const f of pans?.features ?? []) {
      const name = String(f.properties?.name ?? '');
      if (!name.toLowerCase().includes(s)) continue;
      const pts = (f.geometry.type === 'MultiPolygon' ? f.geometry.coordinates.flat(2) : f.geometry.type === 'Polygon' ? f.geometry.coordinates.flat() : []) as number[][];
      if (!pts.length) continue;
      const xs = pts.map((p) => p[0]), ys = pts.map((p) => p[1]);
      out.push({ kind: 'panchayat', id: String(f.properties?.id), label: name, sub: `Panchayat · ${f.properties?.block ?? ''}, ${f.properties?.district ?? ''}`, lng: xs[0], lat: ys[0], bounds: [Math.min(...xs), Math.min(...ys), Math.max(...xs), Math.max(...ys)] });
    }
    return out.slice(0, 12);
  }, [q, d, pans]);

  if (data.error && !d) return <ErrorBox message={data.error} onRetry={data.reload} />;
  if (!d) return <Skeleton h={640} />;
  const sel = areas.find((a) => a.id === picked) ?? null;
  const toggleState = (s: State) => setShown((x) => (x.includes(s) ? x.filter((y) => y !== s) : [...x, s]));
  const t = d.totals;
  const types = t.spotsByType.map((s) => `${s.count} ${s.type.toLowerCase()}`).join(' · ');
  const go = (f: Found) => { setQ(''); if (f.kind === 'area') setPicked(f.id); setFocus({ ...f }); };
  const togglePlan = (p: Plan | 'none') => setPlans((x) => (x.includes(p) ? x.filter((y) => y !== p) : [...x, p]));
  const startDraw = (editId: string | null = null) => {
    const a = editId ? d.areas.find((x) => x.id === editId) : null;
    setReplayOn(false);
    setDraw({ ring: a ? a.area : [], tool: 'hand', rectStart: null, radiusKm: 3, picked: [], history: [], note: null, editId, editTitle: a?.title ?? null });
  };
  const setRing = (ring: Ring, note: string | null = null) => setDraw((x) => (x ? { ...x, ring, note, history: [...x.history.slice(-19), x.ring] } : x));
  const onDrawPoint = (p: [number, number]) => {
    if (!draw) return;
    if (draw.tool === 'rect') {
      if (!draw.rectStart) { setDraw({ ...draw, rectStart: p }); return; }
      setDraw({ ...draw, ring: rectRing(draw.rectStart, p), rectStart: null, tool: 'hand', note: 'Rectangle drawn. Drag a corner to adjust it.', history: [...draw.history, draw.ring] });
    } else if (draw.tool === 'circle') {
      setDraw({ ...draw, ring: circleRing(p, draw.radiusKm * 1000), tool: 'hand', note: `A circle of ${draw.radiusKm} km. Drag corners to adjust it.`, history: [...draw.history, draw.ring] });
    }
  };
  const onDrawPan = (id: string) => {
    if (!draw || !pans) return;
    const picked = draw.picked.includes(id) ? draw.picked.filter((x) => x !== id) : [...draw.picked, id];
    const feats = pans.features.filter((f) => picked.includes(String(f.properties?.id)));
    if (!feats.length) { setDraw({ ...draw, picked, ring: [], note: null, history: [...draw.history, draw.ring] }); return; }
    const o = outline(feats.flatMap((f) => panchayatRings(f.geometry)));
    const names = feats.map((f) => String(f.properties?.name)).join(', ');
    setDraw({ ...draw, picked, ring: simplify(o.ring, 10), history: [...draw.history, draw.ring],
      note: o.exact ? `Outer border of ${names}.` : `${names}: borders don't meet exactly, so this is the tightest outline around them. Drag corners to tidy it.` });
  };

  const nudge = async (a: Area, p: AreaPerson) => {
    try {
      await crm.post(`/api/v1/field-surveys/${a.id}/nudge`, { agentId: p.agentId });
      toast(`Sent to ${p.name}: the squares still to walk in ${p.zoneName ?? a.title}.`);
    } catch (e) { toast(friendlyError(e)); }
  };

  return (
    <div className={`fa${full ? ' is-full' : ''}${full && drawer ? ' has-drawer' : ''}`}>
      {!full && (
        <section className="fa-kpis" aria-label="Across all areas">
          <div className="crm-card fa-kpi"><span>Areas marked</span><strong>{t.areas}</strong><small>{t.active} active · {t.late} overdue · {t.draft} draft</small></div>
          <div className="crm-card fa-kpi"><span>Walked</span><strong>{t.km.toLocaleString('en-IN')} km</strong><small>{t.mainKm} km on main roads, {t.villageKm} on village roads</small></div>
          <div className="crm-card fa-kpi"><span>Spots marked</span><strong>{t.spots.toLocaleString('en-IN')}</strong><small>{types || 'None yet'}</small></div>
          <div className="crm-card fa-kpi"><span>Out mapping today</span><strong>{d.outToday.length}</strong><small>{d.live.length ? `${d.live.filter((l) => l.moving).length} walking right now · ` : ''}{d.outToday.length ? d.outToday.slice(0, 2).map((o) => `${o.name}${o.survey ? ` in ${o.survey}` : ''}, since ${time(o.since)}`).join(' · ') : 'Nobody yet today'}</small></div>
          <div className="crm-card fa-kpi"><span>Cover plan</span><strong>{t.next + t.due} to cover</strong><small>{t.next} next · {t.due} due again · {t.planned} planned · {t.covered} covered</small></div>
          <div className="crm-card fa-kpi"><span>Needs you</span><strong className={t.needs ? 'is-bad' : undefined}>{t.needs}</strong><small className={t.needs ? 'is-bad' : undefined}>{t.needs ? (d.areas ?? []).filter((a) => a.needs).slice(0, 2).map((a) => `${a.title}: ${lastLine(a).text.toLowerCase()}`).join(' · ') : 'Nothing overdue or stuck'}</small></div>
        </section>
      )}

      {!full && (
        <div className="fa-filters">
          <div className="crm-chips" role="group" aria-label="Which areas">
            <button type="button" className="crm-chip" aria-pressed={!shown.length} onClick={() => setShown([])}>All {t.areas}</button>
            {STATES.map((s) => <button key={s} type="button" className="crm-chip" aria-pressed={shown.includes(s)} onClick={() => toggleState(s)}>{LABEL[s]} {(d.areas ?? []).filter((a) => a.state === s).length}</button>)}
          </div>
<div className="crm-chips" role="group" aria-label="Cover plan">
            {PLANS.map((p) => <button key={p} type="button" className="crm-chip ap-plan" style={{ ['--c' as string]: PLAN_COLOR[p] }} aria-pressed={plans.includes(p)} onClick={() => togglePlan(p)}>{PLAN_LABEL[p]} {d.areas.filter((a) => planOf(a) === p).length}</button>)}
          </div>
          <label className="fa-field">Person
            <select className="crm-select" value={agent} onChange={(e) => setAgent(e.target.value)}>
              <option value="">Everyone</option>
              {d.people.map((p) => <option key={p.agentId} value={p.agentId}>{p.name}</option>)}
            </select>
          </label>
          <label className="fa-field">Walked
            <select className="crm-select" value={when} onChange={(e) => setWhen(e.target.value)}>
              {WHEN.map((w) => <option key={w.key} value={w.key}>{w.label}</option>)}
            </select>
          </label>
        </div>
      )}

      <div className="fa-main">
        {(!full || drawer) && (
          <section className="crm-card fa-list" aria-labelledby="fa-list-h">
            <div className="fa-list-head">
              <h2 id="fa-list-h" className="crm-h2">{areas.length} {areas.length === 1 ? 'area' : 'areas'}</h2>
              {full ? <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setDrawer(false)} aria-label="Hide the list"><X size={14} aria-hidden /></button> : <span className="crm-sub">Needing you first</span>}
            </div>
            {full && (
              <div className="fa-list-filters">
                <div className="crm-chips" role="group" aria-label="Which areas">
                  <button type="button" className="crm-chip" aria-pressed={!shown.length} onClick={() => setShown([])}>All</button>
                  {STATES.map((s) => <button key={s} type="button" className="crm-chip" aria-pressed={shown.includes(s)} onClick={() => toggleState(s)}>{LABEL[s]}</button>)}
                </div>
                <div className="crm-chips" role="group" aria-label="Cover plan">
                  {PLANS.map((p) => <button key={p} type="button" className="crm-chip ap-plan" style={{ ['--c' as string]: PLAN_COLOR[p] }} aria-pressed={plans.includes(p)} onClick={() => togglePlan(p)}>{PLAN_LABEL[p]}</button>)}
                </div>
                <select className="crm-select" aria-label="Person" value={agent} onChange={(e) => setAgent(e.target.value)}>
                  <option value="">Everyone</option>
                  {d.people.map((p) => <option key={p.agentId} value={p.agentId}>{p.name}</option>)}
                </select>
              </div>
            )}
            {areas.length === 0 ? <p className="crm-sub" style={{ padding: 16, margin: 0 }}>{d.areas.length ? 'No area matches these filters.' : 'No areas marked yet. Make a field survey to mark one.'}</p> : areas.map((a) => {
              const l = lastLine(a);
              return (
                <button key={a.id} type="button" className={`fa-row${a.id === picked ? ' is-on' : ''}`} aria-pressed={a.id === picked} onClick={() => setPicked(a.id === picked ? null : a.id)}>
                  <span className="fa-row-top">
                    <span className="fa-row-name"><i style={{ background: COLOR[a.state] }} aria-hidden /><strong>{a.title}</strong></span>
                    <span className="fa-pills">
                      {a.plan && <span className="ap-pill" style={{ ['--c' as string]: PLAN_COLOR[a.plan] }}>{PLAN_LABEL[a.plan]}</span>}
                      <span className={`fa-pill is-${a.state}`}>{a.state === 'late' ? `Overdue ${a.overdueDays} d` : LABEL[a.state]}</span>
                    </span>
                  </span>
                  <span className="crm-sub">{place(a)} · {a.assigned ? `${a.submitted} of ${a.assigned} done` : 'nobody given yet'}{a.nextCoverOn && a.plan !== 'next' ? ` · cover again ${day(a.nextCoverOn)}` : ''}</span>
                  {a.note && <span className="fa-row-note">{a.note}</span>}
                  <span className="fa-bar" aria-hidden><i style={{ width: `${a.coverage}%`, background: coverColor(a.coverage) }} /></span>
                  <span className="fa-row-foot"><span>{a.coverage}% walked · {a.km} km · {a.spots} {a.spots === 1 ? 'spot' : 'spots'}</span><span className={l.warn ? 'is-bad' : undefined}>{l.text}</span></span>
                </button>
              );
            })}
          </section>
        )}

        <section className="fa-mapwrap" aria-label="Map of all marked areas">
          <AreasMap draw={draw ? { ring: draw.ring, tool: draw.tool, picked: draw.picked, rectStart: draw.rectStart, editId: draw.editId, onRing: (r) => setRing(r), onPoint: onDrawPoint, onPan: onDrawPan } : null}
            data={d} ids={ids} picked={picked} onPick={setPicked} layers={layers} colorBy={colorBy} personColor={personColor} sat={sat}
            cover={layers.squares ? cover : null} focus={focus} replay={replayOn} />

          <div className="fa-overlay">
            <div className="fa-top">
              <button type="button" className="crm-btn is-secondary is-sm fa-shadow" onClick={() => setFull((f) => !f)} aria-pressed={full}>
                {full ? <><Minimize2 size={15} aria-hidden /> Exit full screen</> : <><Maximize2 size={15} aria-hidden /> Full screen</>}
              </button>
              {full && !drawer && <button type="button" className="crm-btn is-secondary is-sm fa-shadow" onClick={() => setDrawer(true)}><List size={15} aria-hidden /> Areas</button>}
              <div className="fa-search">
                <label className="crm-search fa-shadow"><Search size={16} aria-hidden /><span className="crm-sr">Find a place</span>
                  <input className="crm-input" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Find a panchayat, area or spot" /></label>
                {q.trim().length >= 2 && (
                  <ul className="fa-found" role="listbox" aria-label="Places found">
                    {found.length === 0 && <li className="crm-sub" style={{ padding: '8px 12px' }}>{pans ? 'Nothing found.' : 'Searching…'}</li>}
                    {found.map((f) => <li key={`${f.kind}-${f.id}`}><button type="button" onClick={() => go(f)}><strong>{f.label}</strong><span className="crm-sub">{f.sub}</span></button></li>)}
                  </ul>
                )}
              </div>
              <span className="fa-grow" />
              <div className="fa-seg fa-shadow" role="group" aria-label="Base map">
                <button type="button" aria-pressed={!sat} onClick={() => setSat(false)}>Map</button>
                <button type="button" aria-pressed={sat} onClick={() => setSat(true)}>Satellite</button>
              </div>
              {onNew && <button type="button" className="crm-btn is-sm fa-shadow" aria-pressed={!!draw} onClick={() => (draw ? setDraw(null) : startDraw())}><PenLine size={15} aria-hidden /> {draw ? 'Stop drawing' : 'Draw areas'}</button>}
              <button type="button" className="crm-btn is-secondary is-sm fa-shadow" aria-pressed={replayOn} onClick={() => { setDraw(null); setReplayOn((r) => !r); }}><History size={15} aria-hidden /> Replay a day</button>
              {full && onNew && <button type="button" className="crm-btn is-secondary is-sm fa-shadow" onClick={() => { setFull(false); onNew(); }}>Full form</button>}
            </div>
            <div className="fa-mid">
              <div className="fa-layers" role="group" aria-label="Show on the map">
                {LAYERS.map((l) => <button key={l.key} type="button" className="crm-chip" aria-pressed={layers[l.key]} onClick={() => setLayers((x) => ({ ...x, [l.key]: !x[l.key] }))}>{l.label}</button>)}
                <span className="fa-colorby" role="group" aria-label="Colour areas by">
                  <span>Colour by</span>
                  {(['plan', 'status', 'person', 'coverage'] as ColorBy[]).map((c) => <button key={c} type="button" className="crm-chip" aria-pressed={colorBy === c} onClick={() => setColorBy(c)}>{c === 'plan' ? 'Cover plan' : c === 'status' ? 'Status' : c === 'person' ? 'Person' : 'Walked %'}</button>)}
                </span>
              </div>
              {draw && (
                <DrawPanel key={draw.editId ?? 'new'} ring={draw.ring} tool={draw.tool} onTool={(tool) => setDraw({ ...draw, tool, rectStart: null, note: null })}
                  radiusKm={draw.radiusKm} onRadius={(radiusKm) => setDraw({ ...draw, radiusKm })} rectStarted={!!draw.rectStart} picked={draw.picked.length} note={draw.note}
                  onUndo={() => { const h = [...draw.history]; const prev = h.pop() ?? []; setDraw({ ...draw, ring: prev, history: h, note: null }); }}
                  onClear={() => setDraw({ ...draw, ring: [], picked: [], rectStart: null, note: null, history: [...draw.history, draw.ring] })}
                  onClose={() => setDraw(null)} editId={draw.editId} editTitle={draw.editTitle} toast={toast}
                  onSaved={(id, another) => {
                    void data.reload();
                    if (another) setDraw({ ...draw, ring: [], picked: [], rectStart: null, history: [], note: 'Saved. Draw the next area.' });
                    else { setDraw(null); setPicked(id); }
                  }} />
              )}

              {sel && !replayOn && !draw && (
                <div className="fa-card" role="dialog" aria-label={sel.title}>
                  <div className="fa-card-top"><h2 className="crm-h2">{sel.title}</h2><span className={`fa-pill is-${sel.state}`}>{sel.state === 'late' ? `Overdue ${sel.overdueDays} d` : LABEL[sel.state]}</span></div>
                  <span className="crm-sub">{[sel.panchayat, sel.block, sel.district].filter(Boolean).join(', ')} · {sel.km2} km²{sel.dueDate ? ` · finish by ${day(sel.dueDate)}` : ''} · made by {sel.createdBy}</span>
                  <div className="fa-cover">
                    <span className="fa-cover-top"><span>Area walked</span><strong>{sel.coverage}%</strong></span>
                    <span className="fa-bar" aria-hidden><i style={{ width: `${sel.coverage}%`, background: coverColor(sel.coverage) }} /></span>
                    <span className="crm-sub">{sel.squares - sel.missing} of {sel.squares} squares walked through{layers.squares ? '; red squares on the map are not walked yet' : ''}</span>
                  </div>
                  <div className="fa-card-nums">
                    <span>Walked<strong>{sel.km} km</strong></span>
                    <span>Spots<strong>{sel.spots}</strong></span>
                    <span>To walk<strong className={sel.missing ? 'is-bad' : undefined}>{sel.missing}</strong></span>
                  </div>
                  {sel.spotsByType.length > 0 && <span className="fa-card-line">{sel.spotsByType.slice(0, 4).map((s) => `${s.count} ${s.type.toLowerCase()}`).join(' · ')}</span>}
                  {(sel.outside > 0 || sel.noPhoto > 0) && <span className="fa-card-warn">{[sel.outside ? `${sel.outside} outside the area` : '', sel.noPhoto ? `${sel.noPhoto} without a photo` : ''].filter(Boolean).join(' · ')}. <Link className="wa-link" href={`/admin/field-surveys?tab=spots&survey=${sel.id}`}>Check spots</Link></span>}
                  {sel.people.length > 0 && (
                    <ul className="fa-people">
                      {sel.people.map((p) => {
                        const z = cover?.zones.find((x) => x.agentId === p.agentId);
                        const pct = z?.pct ?? p.zoneCoverage;
                        return (
                          <li key={p.agentId}>
                            <span className="fa-person"><i style={{ background: personColor.get(p.agentId) ?? '#5a6478' }} aria-hidden />
                              <span><strong>{p.name}</strong>{p.zoneName ? ` · ${p.zoneName}` : ''}<span className="crm-sub" style={{ display: 'block' }}>
                                {p.status === 'submitted' ? 'Submitted' : p.status === 'started' ? `Walking${p.lastSyncAt ? `, seen ${ago(p.lastSyncAt)}` : ''}` : 'Not started'} · {p.km} km{pct != null ? ` · zone ${pct}% walked` : ''}
                              </span></span>
                            </span>
                            {p.status !== 'submitted' && sel.state !== 'done' && sel.state !== 'draft' && (z ? z.missing : sel.missing) > 0 && (
                              <button type="button" className="wa-link" onClick={() => void nudge(sel, p)}>Send gaps</button>
                            )}
                          </li>
                        );
                      })}
                    </ul>
                  )}
                  <PlanBox key={sel.id} a={sel} toast={toast} onChanged={() => void data.reload()} onReshape={() => startDraw(sel.id)} onDeleted={() => setPicked(null)} />
                  <div className="fa-card-act">
                    <button type="button" className="crm-btn is-sm" onClick={() => onOpen(sel.id)}>Open survey</button>
                    <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setPicked(null)}>Close</button>
                  </div>
                </div>
              )}
            </div>
          </div>

          {!replayOn && !draw && (
            <div className="fa-legend" aria-label="Map key">
              <strong>On the map</strong>
              {colorBy === 'plan' && PLANS.map((p) => <span key={p}><i style={{ borderColor: PLAN_COLOR[p], background: `${PLAN_COLOR[p]}29` }} />{PLAN_LABEL[p]}</span>)}
              {colorBy === 'status' && <><span><i className="is-active" />Active area</span><span><i className="is-late" />Overdue</span><span><i className="is-done" />Done</span><span><i className="is-draft" />Draft</span></>}
              {colorBy === 'coverage' && <><span><i style={{ borderColor: '#0b6b4a' }} />60% or more walked</span><span><i style={{ borderColor: '#d9822b' }} />25 to 59%</span><span><i style={{ borderColor: '#b42318' }} />Under 25%</span></>}
              {colorBy === 'person' && d.people.slice(0, 8).map((p) => <span key={p.agentId}><i style={{ borderColor: personColor.get(p.agentId) }} />{p.name}</span>)}
              <span><b className="is-main" />Main road walked</span>
              <span><b className="is-village" />Village road walked</span>
              <span><b className="is-unset" />Road type not set</span>
              <span><em className="is-out" />Spot outside its area</span>
              {layers.squares && <span><u className="is-walked" />Square walked <u className="is-missed" />not yet{picked ? '' : ' (pick an area)'}</span>}
              {layers.live && d.live.length > 0 && <span><em className="is-live" />Person now</span>}
            </div>
          )}

          {replayOn && <ReplayBar people={d.people} onClose={() => setReplayOn(false)} />}
        </section>
      </div>
      {!full && <p className="crm-sub" style={{ margin: 0 }}>Each survey&apos;s own page has its answers, photos and a download. <Link className="wa-link" href="/admin/field-surveys?tab=list">See them as a list</Link>.</p>}
    </div>
  );
}

// ─── Day replay ───

/** Shared between the replay bar (which owns the clock) and the map (which draws it). */
const replayBus = { data: null as Replay | null, t: 0, listeners: new Set<() => void>() };
const emit = () => replayBus.listeners.forEach((f) => f());

function ReplayBar({ people, onClose }: { people: { agentId: string; name: string }[]; onClose: () => void }) {
  // Empty until picked: the server then replays the latest day anyone walked.
  const [date, setDate] = useState('');
  const [agent, setAgent] = useState('');
  const [r, setR] = useState<Replay | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const [t, setT] = useState(0);
  const [playing, setPlaying] = useState(false);
  const [speed, setSpeed] = useState(180);
  const tRef = useRef(0);

  useEffect(() => {
    let live = true;
    crm.get<Replay>(`/api/v1/field-surveys/replay?${new URLSearchParams({ ...(date ? { date } : {}), ...(agent ? { agent } : {}) })}`).then((x) => {
      if (!live) return;
      setR(x); setErr(null); setPlaying(false);
      const first = x.segments[0]?.points[0]?.[2] ?? 0;
      setT(first); tRef.current = first;
      replayBus.data = x; replayBus.t = first; emit();
    }).catch((e) => { if (live) setErr(friendlyError(e)); });
    return () => { live = false; };
  }, [date, agent]);
  useEffect(() => () => { replayBus.data = null; emit(); }, []);

  const all = useMemo(() => (r?.segments ?? []).flatMap((s) => s.points), [r]);
  const start = all.length ? Math.min(...all.map((p) => p[2])) : 0;
  const end = all.length ? Math.max(...all.map((p) => p[2])) : 0;

  // The clock: `speed` seconds of the day per second.
  useEffect(() => {
    if (!playing) return;
    let last = performance.now(), raf = 0;
    const step = (now: number) => {
      const dt = now - last; last = now;
      const next = Math.min(end, tRef.current + dt * speed);
      tRef.current = next; replayBus.t = next; emit(); setT(next);
      if (next >= end) { setPlaying(false); return; }
      raf = requestAnimationFrame(step);
    };
    raf = requestAnimationFrame(step);
    return () => cancelAnimationFrame(raf);
  }, [playing, speed, end]);

  const seek = (v: number) => { setT(v); tRef.current = v; replayBus.t = v; emit(); };
  const doneKm = useMemo(() => {
    let m = 0;
    for (const s of r?.segments ?? []) for (let i = 1; i < s.points.length && s.points[i][2] <= t; i++) {
      const [a, b] = [s.points[i - 1], s.points[i]];
      const dy = (b[0] - a[0]) * 111320, dx = (b[1] - a[1]) * 111320 * Math.cos((a[0] * Math.PI) / 180);
      const d = Math.hypot(dx, dy);
      if (d / Math.max(1, (b[2] - a[2]) / 1000) <= 40) m += d;
    }
    return m / 1000;
  }, [r, t]);
  const spotsSoFar = (r?.spots ?? []).filter((s) => new Date(s.at).getTime() <= t).length;
  const pos = (v: number) => (end > start ? ((v - start) / (end - start)) * 100 : 0);

  return (
    <div className="fa-replay" role="region" aria-label="Replay a day">
      <div className="fa-replay-top">
        <button type="button" className="fa-play" aria-label={playing ? 'Pause' : 'Play the day'} disabled={!all.length} onClick={() => { if (t >= end) seek(start); setPlaying((p) => !p); }}>
          {playing ? <Pause size={16} aria-hidden /> : <Play size={16} aria-hidden />}
        </button>
        <div className="fa-replay-what">
          <strong>{r?.name ? `${r.name}'s day` : 'Nobody walked this day'}</strong>
          <span className="crm-sub">{all.length ? `${time(t)} · ${doneKm.toFixed(1)} km of ${r?.km ?? 0} · ${spotsSoFar} ${spotsSoFar === 1 ? 'spot' : 'spots'} marked` : err ?? 'Pick another day or person.'}</span>
        </div>
        <label className="fa-field">Person
          <select className="crm-select" value={agent || r?.agent || ''} onChange={(e) => setAgent(e.target.value)}>
            {(r?.people.length ? r.people : people.map((p) => ({ ...p, km: 0 }))).map((p) => <option key={p.agentId} value={p.agentId}>{p.name}{p.km ? ` (${p.km} km)` : ''}</option>)}
          </select>
        </label>
        {(r?.days?.length ?? 0) > 0 && (
          <label className="fa-field">Days walked
            <select className="crm-select" value={date || r?.date || ''} onChange={(e) => setDate(e.target.value)}>
              {!r?.days?.includes(date || r?.date || '') && <option value={date || r?.date || ''}>{day(date || r?.date || '')}</option>}
              {r?.days?.map((x) => <option key={x} value={x}>{day(x)}</option>)}
            </select>
          </label>
        )}
        <label className="fa-field">Day<input className="crm-input" type="date" value={date || r?.date || ''} max={istToday()} onChange={(e) => e.target.value && setDate(e.target.value)} /></label>
        <label className="fa-field">Speed
          <select className="crm-select" value={speed} onChange={(e) => setSpeed(Number(e.target.value))}>
            {[20, 60, 180, 600].map((s) => <option key={s} value={s}>×{s}</option>)}
          </select>
        </label>
        <button type="button" className="crm-btn is-secondary is-sm" aria-label="Close the replay" onClick={onClose}><X size={14} aria-hidden /></button>
      </div>
      {all.length > 0 && (
        <>
          <div className="fa-replay-track">
            <input type="range" min={start} max={end} step={1000} value={t} aria-label="Time of day" onChange={(e) => { setPlaying(false); seek(Number(e.target.value)); }} />
            {(r?.spots ?? []).map((s) => <i key={s.id} className="is-spot" style={{ left: `${pos(new Date(s.at).getTime())}%` }} title={`${time(s.at)} ${s.name || s.type}`} />)}
            {(r?.stops ?? []).map((s, i) => <i key={i} className={s.kind === 'gap' ? 'is-gap' : 'is-stop'} style={{ left: `${pos(s.from)}%` }} title={`${time(s.from)} ${s.kind === 'gap' ? 'no signal' : 'stopped'} ${s.minutes} min`} />)}
          </div>
          <div className="fa-replay-foot">
            <span>{time(start)} started</span>
            {(r?.stops ?? []).filter((s) => s.minutes >= 20).slice(0, 3).map((s, i) => <span key={i} className={s.kind === 'gap' ? 'is-bad' : 'is-warn'}>{time(s.from)} {s.kind === 'gap' ? 'no signal' : 'stopped'} {s.minutes} min</span>)}
            <span>{time(end)} last point</span>
          </div>
        </>
      )}
    </div>
  );
}

// ─── The map ───

interface DrawState {
  ring: Ring; tool: DrawTool; picked: string[]; rectStart: [number, number] | null; editId: string | null;
  onRing: (r: Ring) => void; onPoint: (p: [number, number]) => void; onPan: (id: string) => void;
}

function AreasMap({ draw, data, ids, picked, onPick, layers, colorBy, personColor, sat, cover, focus, replay }: {
  draw: DrawState | null; data: MapRes; ids: Set<string>; picked: string | null; onPick: (id: string | null) => void; layers: Record<Layer, boolean>;
  colorBy: ColorBy; personColor: Map<string, string>; sat: boolean; cover: Cover | null; focus: Found | null; replay: boolean;
}) {
  const box = useRef<HTMLDivElement | null>(null);
  const mapRef = useRef<maplibregl.Map | null>(null);
  const [ready, setReady] = useState(0);
  const onPickRef = useRef(onPick);
  const liveMarkers = useRef<maplibregl.Marker[]>([]);
  const replayMarker = useRef<maplibregl.Marker | null>(null);
  const panLoaded = useRef(false);
  const drawRef = useRef(draw);
  const handles = useRef<maplibregl.Marker[]>([]);
  useEffect(() => { onPickRef.current = onPick; drawRef.current = draw; });

  useEffect(() => {
    if (!box.current) return;
    const map = new maplibregl.Map({ container: box.current, style: sat ? SATELLITE : getBasemapStyle('streets'), center: [87.6, 25.9], zoom: 7.6, attributionControl: { compact: true } });
    mapRef.current = map;
    panLoaded.current = false;
    map.addControl(new maplibregl.NavigationControl({ showCompass: false }), 'bottom-right');
    let done = false;
    const add = () => {
      if (done || map.getSource('fa-areas')) return;
      done = true;
      map.addSource('fa-pan', { type: 'geojson', data: EMPTY, promoteId: 'id' });
      for (const id of ['fa-cells', 'fa-zones', 'fa-tracks', 'fa-spots', 'fa-hoard', 'fa-replay', 'fa-replay-pts']) map.addSource(id, { type: 'geojson', data: EMPTY });
      map.addSource('fa-areas', { type: 'geojson', data: EMPTY, promoteId: 'id' });
      map.addSource('fa-draft', { type: 'geojson', data: EMPTY });
      map.addLayer({ id: 'fa-pan-fill', type: 'fill', source: 'fa-pan', layout: { visibility: 'none' }, paint: { 'fill-color': '#0a72d6', 'fill-opacity': ['case', ['boolean', ['feature-state', 'picked'], false], 0.3, 0.01] } });
      map.addLayer({ id: 'fa-pan-line', type: 'line', source: 'fa-pan', layout: { visibility: 'none' }, paint: { 'line-color': '#5a6478', 'line-width': 0.8, 'line-opacity': 0.5 } });
      map.addLayer({ id: 'fa-area-fill', type: 'fill', source: 'fa-areas', paint: { 'fill-color': ['get', 'color'], 'fill-opacity': ['case', ['==', ['get', 'picked'], 1], 0.06, ['==', ['get', 'state'], 'draft'], 0.03, 0.14] } });
      map.addLayer({ id: 'fa-cells', type: 'fill', source: 'fa-cells', paint: { 'fill-color': ['case', ['==', ['get', 'walked'], 1], '#0b6b4a', '#b42318'], 'fill-opacity': ['case', ['==', ['get', 'walked'], 1], 0.3, 0.2], 'fill-outline-color': 'rgba(255,255,255,0.6)' } });
      map.addLayer({ id: 'fa-area-line', type: 'line', source: 'fa-areas', filter: ['!', ['in', ['get', 'state'], ['literal', ['late', 'draft']]]], paint: { 'line-color': ['get', 'color'], 'line-width': ['case', ['==', ['get', 'picked'], 1], 4, 2.5] } });
      map.addLayer({ id: 'fa-area-dash', type: 'line', source: 'fa-areas', filter: ['in', ['get', 'state'], ['literal', ['late', 'draft']]], paint: { 'line-color': ['get', 'color'], 'line-width': ['case', ['==', ['get', 'picked'], 1], 4, 2.5], 'line-dasharray': [2.5, 1.5] } });
      map.addLayer({ id: 'fa-zones', type: 'line', source: 'fa-zones', paint: { 'line-color': ['get', 'color'], 'line-width': 2.5, 'line-dasharray': [1, 1] } });
      map.addLayer({ id: 'fa-track-casing', type: 'line', source: 'fa-tracks', layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#ffffff', 'line-width': 5 } });
      map.addLayer({ id: 'fa-track-main', type: 'line', source: 'fa-tracks', filter: ['==', ['get', 'kind'], 'main'], layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#0a4e94', 'line-width': 3 } });
      map.addLayer({ id: 'fa-track-village', type: 'line', source: 'fa-tracks', filter: ['==', ['get', 'kind'], 'village'], layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#d9822b', 'line-width': 3, 'line-dasharray': [2, 1.2] } });
      map.addLayer({ id: 'fa-track-unset', type: 'line', source: 'fa-tracks', filter: ['==', ['get', 'kind'], 'unset'], layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#6b7280', 'line-width': 3 } });
      map.addLayer({ id: 'fa-replay-all', type: 'line', source: 'fa-replay', filter: ['==', ['get', 'part'], 'all'], layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#7b3fe4', 'line-width': 3, 'line-opacity': 0.25 } });
      map.addLayer({ id: 'fa-replay-done', type: 'line', source: 'fa-replay', filter: ['==', ['get', 'part'], 'done'], layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#7b3fe4', 'line-width': 4 } });
      map.addLayer({ id: 'fa-replay-pts', type: 'circle', source: 'fa-replay-pts', paint: { 'circle-radius': ['case', ['==', ['get', 'kind'], 'spot'], 6, 7], 'circle-color': ['match', ['get', 'kind'], 'spot', '#ffffff', 'gap', '#b42318', '#d9822b'], 'circle-stroke-color': ['match', ['get', 'kind'], 'spot', '#0f172a', '#ffffff'], 'circle-stroke-width': 2 } });
      map.addLayer({ id: 'fa-hoard', type: 'circle', source: 'fa-hoard', paint: { 'circle-radius': 5, 'circle-color': '#7b3fe4', 'circle-stroke-color': '#ffffff', 'circle-stroke-width': 1.5 } });
      map.addLayer({ id: 'fa-draft-fill', type: 'fill', source: 'fa-draft', filter: ['==', ['geometry-type'], 'Polygon'], paint: { 'fill-color': '#d9822b', 'fill-opacity': 0.18 } });
      map.addLayer({ id: 'fa-draft-line', type: 'line', source: 'fa-draft', filter: ['==', ['geometry-type'], 'LineString'], paint: { 'line-color': '#d9822b', 'line-width': 3, 'line-dasharray': [2, 1] } });
      map.addLayer({ id: 'fa-draft-pt', type: 'circle', source: 'fa-draft', filter: ['==', ['geometry-type'], 'Point'], paint: { 'circle-radius': 6, 'circle-color': '#d9822b', 'circle-stroke-color': '#fff', 'circle-stroke-width': 2 } });
      map.addLayer({ id: 'fa-spots', type: 'circle', source: 'fa-spots', paint: { 'circle-radius': ['case', ['get', 'inside'], 4.5, 5.5], 'circle-color': ['case', ['get', 'inside'], '#ffffff', '#d9822b'], 'circle-stroke-color': ['case', ['get', 'inside'], '#0f172a', '#ffffff'], 'circle-stroke-width': 1.5 } });
      map.on('click', 'fa-area-fill', (e) => { if (drawRef.current) return; const id = e.features?.[0]?.properties?.id as string | undefined; if (id) onPickRef.current(id); });
      // While drawing, clicks place corners (or the rectangle and circle points, or pick panchayats) instead of choosing areas.
      map.on('click', (e) => {
        const dr = drawRef.current;
        if (!dr) return;
        const p: [number, number] = [Number(e.lngLat.lng.toFixed(6)), Number(e.lngLat.lat.toFixed(6))];
        if (dr.tool === 'hand') dr.onRing([...dr.ring, p]);
        else if (dr.tool === 'pick') { const f = map.queryRenderedFeatures(e.point, { layers: ['fa-pan-fill'] })[0]; const id = f?.properties?.id; if (id != null) dr.onPan(String(id)); }
        else dr.onPoint(p);
      });
      map.on('mouseenter', 'fa-area-fill', () => { map.getCanvas().style.cursor = 'pointer'; });
      map.on('mouseleave', 'fa-area-fill', () => { map.getCanvas().style.cursor = ''; });
      const pop = new maplibregl.Popup({ closeButton: false, offset: 8 });
      map.on('mouseenter', 'fa-spots', (e) => { const p = e.features?.[0]?.properties; if (!p) return; pop.setLngLat(e.lngLat).setText(`${p.name || p.type} · ${p.person}${p.inside ? '' : ' · outside the area'}`).addTo(map); });
      map.on('mouseleave', 'fa-spots', () => pop.remove());
      map.on('mouseenter', 'fa-hoard', (e) => { const p = e.features?.[0]?.properties; if (!p) return; pop.setLngLat(e.lngLat).setText(`${p.kind}: ${p.place} (${p.status})`).addTo(map); });
      map.on('mouseleave', 'fa-hoard', () => pop.remove());
      map.on('mouseenter', 'fa-replay-pts', (e) => { const p = e.features?.[0]?.properties; if (!p) return; pop.setLngLat(e.lngLat).setText(String(p.label)).addTo(map); });
      map.on('mouseleave', 'fa-replay-pts', () => pop.remove());
      setReady((n) => n + 1);
    };
    map.on('style.load', add);
    map.on('load', add);
    if (map.isStyleLoaded()) add();
    // The box changes size with full screen and as the page settles.
    const ro = new ResizeObserver(() => map.resize());
    ro.observe(box.current);
    return () => { ro.disconnect(); handles.current.forEach((m) => m.remove()); handles.current = []; liveMarkers.current.forEach((m) => m.remove()); replayMarker.current?.remove(); replayMarker.current = null; map.remove(); mapRef.current = null; };
  }, [sat]);

  // Areas, routes, spots, hoardings, zones and squares.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const set = (id: string, fc: FC) => (map.getSource(id) as maplibregl.GeoJSONSource | undefined)?.setData(fc);
    const colorOf = (a: Area) => colorBy === 'plan' ? PLAN_COLOR[planOf(a)] : colorBy === 'coverage' ? coverColor(a.coverage) : colorBy === 'person' ? personColor.get(a.people[0]?.agentId ?? '') ?? '#8a94a6' : COLOR[a.state];
    set('fa-areas', { type: 'FeatureCollection', features: data.areas.filter((a) => ids.has(a.id) && a.area.length >= 3 && a.id !== draw?.editId).map((a) => ({
      type: 'Feature', properties: { id: a.id, state: a.state, color: colorOf(a), picked: a.id === picked ? 1 : 0 },
      geometry: { type: 'Polygon', coordinates: [[...a.area, a.area[0]]] },
    })) });
    set('fa-tracks', layers.routes && !replay ? { type: 'FeatureCollection', features: data.tracks.filter((t) => ids.has(t.surveyId) && t.points.length > 1).map((t) => ({
      type: 'Feature', properties: { kind: t.main ? 'main' : t.roadType ? 'village' : 'unset' }, geometry: { type: 'LineString', coordinates: t.points.map(([lat, lng]) => [lng, lat]) },
    })) } : EMPTY);
    set('fa-spots', layers.spots && !replay ? { type: 'FeatureCollection', features: data.spots.filter((s) => ids.has(s.surveyId)).map((s) => ({
      type: 'Feature', properties: { inside: s.inside, type: s.type, name: s.name ?? '', person: s.person }, geometry: { type: 'Point', coordinates: [s.lng, s.lat] },
    })) } : EMPTY);
    set('fa-hoard', layers.hoardings ? { type: 'FeatureCollection', features: data.hoardings.map((h) => ({
      type: 'Feature', properties: { place: h.place, kind: h.kind, status: h.status }, geometry: { type: 'Point', coordinates: [h.lng, h.lat] },
    })) } : EMPTY);
    const sel = data.areas.find((a) => a.id === picked);
    set('fa-zones', { type: 'FeatureCollection', features: (sel?.people ?? []).filter((p) => p.zone && p.zone.length >= 3).map((p) => ({
      type: 'Feature', properties: { color: personColor.get(p.agentId) ?? '#5a6478' }, geometry: { type: 'LineString', coordinates: [...p.zone!, p.zone![0]] },
    })) });
    const g = cover?.grid;
    set('fa-cells', g && !replay ? { type: 'FeatureCollection', features: [
      ...g.walked.map((c) => ({ type: 'Feature' as const, properties: { walked: 1 }, geometry: { type: 'Polygon' as const, coordinates: [[...cellRing(g, c), cellRing(g, c)[0]]] } })),
      ...g.missed.map((c) => ({ type: 'Feature' as const, properties: { walked: 0 }, geometry: { type: 'Polygon' as const, coordinates: [[...cellRing(g, c), cellRing(g, c)[0]]] } })),
    ] } : EMPTY);
  }, [data, ids, picked, layers.routes, layers.spots, layers.hoardings, colorBy, personColor, cover, replay, draw?.editId, ready]);

  // The shape being drawn: its outline, a handle on each corner to drag, and a small dot between corners to add one.
  const drawRing = draw?.ring;
  const drawTool = draw?.tool;
  const rectStart = draw?.rectStart;
  useEffect(() => {
    const map = mapRef.current;
    handles.current.forEach((m) => m.remove());
    handles.current = [];
    if (!map || !ready) return;
    const src = map.getSource('fa-draft') as maplibregl.GeoJSONSource | undefined;
    if (!drawRing) { src?.setData(EMPTY); map.doubleClickZoom.enable(); map.getCanvas().style.cursor = ''; return; }
    map.doubleClickZoom.disable();
    map.getCanvas().style.cursor = 'crosshair';
    const ring = drawRing;
    const closed = ring.length >= 3 ? [...ring, ring[0]] : ring;
    src?.setData({ type: 'FeatureCollection', features: [
      ...(ring.length >= 3 ? [{ type: 'Feature' as const, properties: {}, geometry: { type: 'Polygon' as const, coordinates: [closed] } }] : []),
      ...(ring.length >= 2 ? [{ type: 'Feature' as const, properties: {}, geometry: { type: 'LineString' as const, coordinates: closed } }] : []),
      ...(rectStart ? [{ type: 'Feature' as const, properties: {}, geometry: { type: 'Point' as const, coordinates: rectStart } }] : []),
    ] });
    if (ring.length > 150) return;
    ring.forEach((c, i) => {
      const el = document.createElement('div');
      el.className = 'fs-corner';
      el.textContent = String(i + 1);
      el.title = 'Drag to move this corner';
      const m = new maplibregl.Marker({ element: el, draggable: true }).setLngLat(c).addTo(map);
      m.on('dragend', () => {
        const p = m.getLngLat();
        const next = [...(drawRef.current?.ring ?? ring)];
        next[i] = [Number(p.lng.toFixed(6)), Number(p.lat.toFixed(6))];
        drawRef.current?.onRing(next);
      });
      el.addEventListener('click', (ev) => ev.stopPropagation());
      handles.current.push(m);
    });
    if (ring.length >= 3) ring.forEach((c, i) => {
      const n = ring[(i + 1) % ring.length];
      const el = document.createElement('button');
      el.type = 'button';
      el.className = 'fs-mid';
      el.title = 'Add a corner here';
      el.setAttribute('aria-label', `Add a corner between ${i + 1} and ${((i + 1) % ring.length) + 1}`);
      el.addEventListener('click', (ev) => {
        ev.stopPropagation();
        const next = [...ring];
        next.splice(i + 1, 0, [Number(((c[0] + n[0]) / 2).toFixed(6)), Number(((c[1] + n[1]) / 2).toFixed(6))]);
        drawRef.current?.onRing(next);
      });
      handles.current.push(new maplibregl.Marker({ element: el }).setLngLat([(c[0] + n[0]) / 2, (c[1] + n[1]) / 2]).addTo(map));
    });
  }, [drawRing, drawTool, rectStart, ready]);

  // Where people are now: a dot with the name, faded when the last point is over 10 minutes old.
  useEffect(() => {
    const map = mapRef.current;
    liveMarkers.current.forEach((m) => m.remove());
    liveMarkers.current = [];
    if (!map || !ready || !layers.live || replay) return;
    liveMarkers.current = data.live.map((l) => {
      const el = document.createElement('div');
      el.className = `fa-live${l.moving ? '' : ' is-old'}`;
      el.style.setProperty('--c', personColor.get(l.agentId) ?? '#7b3fe4');
      el.innerHTML = '<i></i><span></span>';
      (el.querySelector('span') as HTMLSpanElement).textContent = `${l.name} · ${ago(l.at)}`;
      el.title = `${l.name}${l.survey ? ` in ${l.survey}` : ''}, ${ago(l.at)}`;
      return new maplibregl.Marker({ element: el, anchor: 'left', offset: [-8, 0] }).setLngLat([l.lng, l.lat]).addTo(map);
    });
  }, [data, layers.live, personColor, replay, ready]);

  // Panchayat lines, fetched the first time they're asked for.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const src = map.getSource('fa-pan') as maplibregl.GeoJSONSource | undefined;
    const picking = draw?.tool === 'pick';
    map.setLayoutProperty('fa-pan-fill', 'visibility', picking ? 'visible' : 'none');
    if (!layers.panchayats && !picking) { map.setLayoutProperty('fa-pan-line', 'visibility', 'none'); return; }
    map.setLayoutProperty('fa-pan-line', 'visibility', 'visible');
    if (panLoaded.current) return;
    panLoaded.current = true;
    void fetch('/data/panchayat-areas.geojson').then((r) => r.json()).then((fc: FC) => src?.setData(fc)).catch(() => { panLoaded.current = false; });
  }, [layers.panchayats, draw?.tool, ready]);

  // Picked panchayats shaded.
  const pickedKey = (draw?.picked ?? []).join(',');
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready || !map.getSource('fa-pan')) return;
    map.removeFeatureState({ source: 'fa-pan' });
    for (const id of pickedKey ? pickedKey.split(',') : []) map.setFeatureState({ source: 'fa-pan', id }, { picked: true });
  }, [pickedKey, ready]);

  // Fit: the chosen area, else everything shown.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready || replay) return;
    const b = new maplibregl.LngLatBounds();
    const list = data.areas.filter((a) => (picked ? a.id === picked : ids.has(a.id)));
    list.forEach((a) => a.area.forEach((c) => b.extend(c)));
    if (!b.isEmpty()) map.fitBounds(b, { padding: picked ? { top: 110, bottom: 60, left: 60, right: 400 } : 60, maxZoom: 15, duration: picked ? 500 : 0 });
  }, [picked, ids, data, ready, replay]);

  // A place found by the search.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready || !focus) return;
    if (focus.bounds) map.fitBounds([[focus.bounds[0], focus.bounds[1]], [focus.bounds[2], focus.bounds[3]]], { padding: 80, maxZoom: 16, duration: 600 });
    else map.flyTo({ center: [focus.lng, focus.lat], zoom: 16, duration: 600 });
  }, [focus, ready]);

  // Replay: the whole day faint, the part walked so far strong, a moving dot, spots and stops as they happen.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const draw = () => {
      const r = replay ? replayBus.data : null;
      const set = (id: string, fc: FC) => (map.getSource(id) as maplibregl.GeoJSONSource | undefined)?.setData(fc);
      if (!r || !r.segments.length) { set('fa-replay', EMPTY); set('fa-replay-pts', EMPTY); replayMarker.current?.remove(); replayMarker.current = null; return; }
      const t = replayBus.t;
      const feats: GeoJSON.Feature[] = [];
      let head: [number, number] | null = null;
      for (const s of r.segments) {
        const coords = s.points.map((p) => [p[1], p[0]]);
        if (coords.length > 1) feats.push({ type: 'Feature', properties: { part: 'all' }, geometry: { type: 'LineString', coordinates: coords } });
        const done = s.points.filter((p) => p[2] <= t);
        if (done.length > 1) feats.push({ type: 'Feature', properties: { part: 'done' }, geometry: { type: 'LineString', coordinates: done.map((p) => [p[1], p[0]]) } });
        if (done.length) { const l = done[done.length - 1]; head = [l[1], l[0]]; }
      }
      set('fa-replay', { type: 'FeatureCollection', features: feats });
      set('fa-replay-pts', { type: 'FeatureCollection', features: [
        ...r.spots.filter((s) => new Date(s.at).getTime() <= t).map((s) => ({ type: 'Feature' as const, properties: { kind: 'spot', label: `${time(s.at)} · ${s.name || s.type}` }, geometry: { type: 'Point' as const, coordinates: [s.lng, s.lat] } })),
        ...r.stops.filter((s) => s.from <= t).map((s) => ({ type: 'Feature' as const, properties: { kind: s.kind, label: `${time(s.from)} · ${s.kind === 'gap' ? 'no signal' : 'stopped'} ${s.minutes} min` }, geometry: { type: 'Point' as const, coordinates: [s.lng, s.lat] } })),
      ] });
      if (head) {
        if (!replayMarker.current) {
          const el = document.createElement('div');
          el.className = 'fa-live is-replay';
          el.innerHTML = '<i></i>';
          replayMarker.current = new maplibregl.Marker({ element: el }).setLngLat(head).addTo(map);
        } else replayMarker.current.setLngLat(head);
      }
    };
    let fitted: Replay | null = null;
    const onChange = () => {
      draw();
      const r = replay ? replayBus.data : null;
      if (r && r !== fitted && r.segments.length) {
        fitted = r;
        const b = new maplibregl.LngLatBounds();
        r.segments.forEach((s) => s.points.forEach((p) => b.extend([p[1], p[0]])));
        map.fitBounds(b, { padding: { top: 110, bottom: 190, left: 60, right: 60 }, maxZoom: 16, duration: 500 });
      }
    };
    replayBus.listeners.add(onChange);
    onChange();
    return () => { replayBus.listeners.delete(onChange); };
  }, [replay, ready]);

  return <div ref={box} className="fa-map" />;
}
