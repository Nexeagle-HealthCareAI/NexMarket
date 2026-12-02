'use client';

import { useEffect, useMemo, useRef, useState } from 'react';
import Link from 'next/link';
import * as maplibregl from '@/lib/geo/maplibre';
import 'maplibre-gl/dist/maplibre-gl.css';
import { getBasemapStyle } from '@/lib/geo/mapStyle';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Skeleton, useLoader } from '@/components/crm/ui';

type State = 'active' | 'late' | 'done' | 'draft';
interface Area {
  id: string; title: string; status: string; state: State; dueDate?: string | null; overdueDays: number; createdBy: string; closedAt?: string | null;
  area: [number, number][]; panchayat?: string | null; block?: string | null; district?: string | null;
  assigned: number; started: number; submitted: number; notStartedDays?: number | null; needs: boolean;
  people: { agentId: string; name: string; status: string; lastSyncAt?: string | null }[];
  km: number; spots: number; outside: number; spotsByType: { type: string; count: number }[];
  lastAt?: string | null; lastBy?: string | null; quietDays?: number | null;
}
interface MapRes {
  totals: { areas: number; active: number; late: number; done: number; draft: number; needs: number; km: number; mainKm: number; villageKm: number; spots: number; spotsByType: { type: string; count: number }[] };
  outToday: { name: string; survey?: string | null; since: string }[];
  areas: Area[];
  tracks: { surveyId: string; agentId: string; roadType?: string | null; main: boolean; points: [number, number][] }[];
  spots: { surveyId: string; type: string; name?: string | null; person: string; lat: number; lng: number; takenAt: string; inside: boolean }[];
  hoardings: { lat: number; lng: number; place: string; kind: string; status: string }[];
  people: { agentId: string; name: string }[];
}

const COLOR: Record<State, string> = { active: '#0a72d6', late: '#b42318', done: '#0b6b4a', draft: '#8a94a6' };
const LABEL: Record<State, string> = { active: 'Active', late: 'Overdue', done: 'Done', draft: 'Draft' };
const STATES: State[] = ['active', 'late', 'done', 'draft'];
const WHEN = [{ key: '', label: 'Any time' }, { key: '7', label: 'Last 7 days' }, { key: '30', label: 'Last 30 days' }, { key: '90', label: 'Last 3 months' }];
const LAYERS = [{ key: 'routes', label: 'Routes walked' }, { key: 'spots', label: 'Spots' }, { key: 'panchayats', label: 'Panchayat lines' }, { key: 'hoardings', label: 'Hoardings' }] as const;
type Layer = (typeof LAYERS)[number]['key'];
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
const time = (s: string) => new Date(s).toLocaleTimeString('en-IN', { hour: 'numeric', minute: '2-digit' });
const order = (a: Area) => (a.needs || a.state === 'late' ? 0 : a.state === 'active' ? 1 : a.state === 'draft' ? 2 : 3);
const place = (a: Area) => [a.panchayat, a.district].filter(Boolean).join(', ') || 'Place not known';

/** The short line under each area: what needs doing, else who walked last. */
function lastLine(a: Area): { text: string; warn: boolean } {
  if (a.state === 'late') return { text: a.quietDays != null ? `Overdue ${a.overdueDays} d · no walk for ${a.quietDays} d` : `Overdue ${a.overdueDays} days`, warn: true };
  if (a.state === 'draft') return { text: 'Not given out', warn: false };
  if (a.notStartedDays != null) return { text: a.assigned ? `Not started · given ${a.notStartedDays} d ago` : 'Nobody given yet', warn: a.notStartedDays >= 2 };
  if (a.state === 'done') return { text: a.closedAt ? `Closed ${day(a.closedAt)}` : 'Everyone submitted', warn: false };
  if (a.needs && a.quietDays != null) return { text: `No walk for ${a.quietDays} days`, warn: true };
  return { text: a.lastAt ? `${a.lastBy} · ${ago(a.lastAt)}` : 'Nothing walked yet', warn: false };
}

/**
 * Field mapping → All areas: every marked boundary on one map, with the routes walked and the spots marked inside it,
 * a list ordered by what needs attention, and a card for the chosen area.
 */
export function AllAreas({ onOpen }: { onOpen: (id: string) => void }) {
  const [agent, setAgent] = useState('');
  const [when, setWhen] = useState('');
  const [shown, setShown] = useState<State[]>([]);
  const [layers, setLayers] = useState<Record<Layer, boolean>>({ routes: true, spots: true, panchayats: false, hoardings: false });
  const [picked, setPicked] = useState<string | null>(null);
  const [today] = useState(() => new Date());
  const qs = useMemo(() => {
    const sp = new URLSearchParams();
    if (agent) sp.set('agent', agent);
    if (when) sp.set('from', ymd(new Date(today.getTime() - Number(when) * 86400000)));
    return sp.toString();
  }, [agent, when, today]);
  const data = useLoader(() => crm.get<MapRes>(`/api/v1/field-surveys/map${qs ? `?${qs}` : ''}`), [qs]);
  const d = data.data;

  const areas = useMemo(() => (d?.areas ?? []).filter((a) => !shown.length || shown.includes(a.state))
    .sort((a, b) => order(a) - order(b) || (b.lastAt ?? '').localeCompare(a.lastAt ?? '')), [d, shown]);
  const ids = useMemo(() => new Set(areas.map((a) => a.id)), [areas]);
  const sel = areas.find((a) => a.id === picked) ?? null;
  const toggleState = (s: State) => setShown((x) => (x.includes(s) ? x.filter((y) => y !== s) : [...x, s]));

  if (data.error && !d) return <ErrorBox message={data.error} onRetry={data.reload} />;
  if (!d) return <Skeleton h={640} />;
  const t = d.totals;
  const types = t.spotsByType.map((s) => `${s.count} ${s.type.toLowerCase()}`).join(' · ');

  return (
    <div className="fa">
      <section className="fa-kpis" aria-label="Across all areas">
        <div className="crm-card fa-kpi"><span>Areas marked</span><strong>{t.areas}</strong><small>{t.active} active · {t.late} overdue · {t.draft} draft</small></div>
        <div className="crm-card fa-kpi"><span>Walked</span><strong>{t.km.toLocaleString('en-IN')} km</strong><small>{t.mainKm} km on main roads, {t.villageKm} on village roads</small></div>
        <div className="crm-card fa-kpi"><span>Spots marked</span><strong>{t.spots.toLocaleString('en-IN')}</strong><small>{types || 'None yet'}</small></div>
        <div className="crm-card fa-kpi"><span>Out mapping today</span><strong>{d.outToday.length}</strong><small>{d.outToday.length ? d.outToday.slice(0, 2).map((o) => `${o.name}${o.survey ? ` in ${o.survey}` : ''}, since ${time(o.since)}`).join(' · ') : 'Nobody yet today'}</small></div>
        <div className="crm-card fa-kpi"><span>Needs you</span><strong className={t.needs ? 'is-bad' : undefined}>{t.needs}</strong><small className={t.needs ? 'is-bad' : undefined}>{t.needs ? (d.areas ?? []).filter((a) => a.needs).slice(0, 2).map((a) => `${a.title}: ${lastLine(a).text.toLowerCase()}`).join(' · ') : 'Nothing overdue or stuck'}</small></div>
      </section>

      <div className="fa-filters">
        <div className="crm-chips" role="group" aria-label="Which areas">
          <button type="button" className="crm-chip" aria-pressed={!shown.length} onClick={() => setShown([])}>All {t.areas}</button>
          {STATES.map((s) => <button key={s} type="button" className="crm-chip" aria-pressed={shown.includes(s)} onClick={() => toggleState(s)}>{LABEL[s]} {(d.areas ?? []).filter((a) => a.state === s).length}</button>)}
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

      <div className="fa-main">
        <section className="crm-card fa-list" aria-labelledby="fa-list-h">
          <div className="fa-list-head"><h2 id="fa-list-h" className="crm-h2">{areas.length} {areas.length === 1 ? 'area' : 'areas'}</h2><span className="crm-sub">Needing you first</span></div>
          {areas.length === 0 ? <p className="crm-sub" style={{ padding: 16, margin: 0 }}>{d.areas.length ? 'No area matches these filters.' : 'No areas marked yet. Make a field survey to mark one.'}</p> : areas.map((a) => {
            const l = lastLine(a);
            const pct = a.assigned ? Math.round((100 * a.submitted) / a.assigned) : 0;
            return (
              <button key={a.id} type="button" className={`fa-row${a.id === picked ? ' is-on' : ''}`} aria-pressed={a.id === picked} onClick={() => setPicked(a.id === picked ? null : a.id)}>
                <span className="fa-row-top">
                  <span className="fa-row-name"><i style={{ background: COLOR[a.state] }} aria-hidden /><strong>{a.title}</strong></span>
                  <span className={`fa-pill is-${a.state}`}>{a.state === 'late' ? `Overdue ${a.overdueDays} d` : LABEL[a.state]}</span>
                </span>
                <span className="crm-sub">{place(a)} · {a.assigned ? `${a.submitted} of ${a.assigned} done` : 'nobody given yet'}</span>
                <span className="fa-bar" aria-hidden><i style={{ width: `${pct}%`, background: COLOR[a.state] }} /></span>
                <span className="fa-row-foot"><span>{a.km} km · {a.spots} {a.spots === 1 ? 'spot' : 'spots'}</span><span className={l.warn ? 'is-bad' : undefined}>{l.text}</span></span>
              </button>
            );
          })}
        </section>

        <section className="fa-mapwrap" aria-label="Map of all marked areas">
          <AreasMap data={d} ids={ids} picked={picked} onPick={setPicked} layers={layers} />
          <div className="fa-layers" role="group" aria-label="Show on the map">
            {LAYERS.map((l) => <button key={l.key} type="button" className="crm-chip" aria-pressed={layers[l.key]} onClick={() => setLayers((x) => ({ ...x, [l.key]: !x[l.key] }))}>{l.label}</button>)}
          </div>
          <div className="fa-legend" aria-label="Map key">
            <strong>On the map</strong>
            <span><i className="is-active" />Active area</span>
            <span><i className="is-late" />Overdue</span>
            <span><i className="is-done" />Done</span>
            <span><i className="is-draft" />Draft</span>
            <span><b className="is-main" />Main road walked</span>
            <span><b className="is-village" />Village road walked</span>
            <span><b className="is-unset" />Road type not set</span>
            <span><em className="is-out" />Spot outside its area</span>
          </div>
          {sel && (
            <div className="fa-card" role="dialog" aria-label={sel.title}>
              <div className="fa-card-top"><h2 className="crm-h2">{sel.title}</h2><span className={`fa-pill is-${sel.state}`}>{sel.state === 'late' ? `Overdue ${sel.overdueDays} d` : LABEL[sel.state]}</span></div>
              <span className="crm-sub">{[sel.panchayat, sel.block, sel.district].filter(Boolean).join(', ')}{sel.dueDate ? ` · finish by ${day(sel.dueDate)}` : ''} · made by {sel.createdBy}</span>
              <div className="fa-card-nums">
                <span>Walked<strong>{sel.km} km</strong></span>
                <span>Spots<strong>{sel.spots}</strong></span>
                <span>Done<strong>{sel.submitted} of {sel.assigned}</strong></span>
              </div>
              {sel.spotsByType.length > 0 && <span className="fa-card-line">{sel.spotsByType.slice(0, 4).map((s) => `${s.count} ${s.type.toLowerCase()}`).join(' · ')}</span>}
              {sel.outside > 0 && <span className="fa-card-warn">{sel.outside} {sel.outside === 1 ? 'spot' : 'spots'} marked outside the area, shown in orange</span>}
              {sel.people.length > 0 && <span className="fa-card-line">{sel.people.map((p) => `${p.name}: ${p.status === 'submitted' ? 'submitted' : p.status === 'started' ? `walking${p.lastSyncAt ? `, seen ${ago(p.lastSyncAt)}` : ''}` : 'not started'}`).join(' · ')}</span>}
              <div className="fa-card-act">
                <button type="button" className="crm-btn is-sm" onClick={() => onOpen(sel.id)}>Open survey</button>
                <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setPicked(null)}>Close</button>
              </div>
            </div>
          )}
        </section>
      </div>
      <p className="crm-sub" style={{ margin: 0 }}>Each survey&apos;s own page has its answers, photos and a download. <Link className="wa-link" href="/admin/field-surveys?tab=list">See them as a list</Link>.</p>
    </div>
  );
}

/** The map: areas coloured by state, routes by road kind, spots (orange when outside their area), panchayats and hoardings on request. */
function AreasMap({ data, ids, picked, onPick, layers }: { data: MapRes; ids: Set<string>; picked: string | null; onPick: (id: string | null) => void; layers: Record<Layer, boolean> }) {
  const box = useRef<HTMLDivElement | null>(null);
  const mapRef = useRef<maplibregl.Map | null>(null);
  const [ready, setReady] = useState(0);
  const onPickRef = useRef(onPick);
  useEffect(() => { onPickRef.current = onPick; });

  useEffect(() => {
    if (!box.current) return;
    const map = new maplibregl.Map({ container: box.current, style: getBasemapStyle('streets'), center: [87.6, 25.9], zoom: 7.6, attributionControl: { compact: true } });
    mapRef.current = map;
    map.addControl(new maplibregl.NavigationControl({ showCompass: false }), 'top-right');
    let done = false;
    const add = () => {
      if (done || map.getSource('fa-areas')) return;
      done = true;
      map.addSource('fa-pan', { type: 'geojson', data: EMPTY });
      map.addSource('fa-areas', { type: 'geojson', data: EMPTY, promoteId: 'id' });
      map.addSource('fa-tracks', { type: 'geojson', data: EMPTY });
      map.addSource('fa-spots', { type: 'geojson', data: EMPTY });
      map.addSource('fa-hoard', { type: 'geojson', data: EMPTY });
      map.addLayer({ id: 'fa-pan-line', type: 'line', source: 'fa-pan', paint: { 'line-color': '#5a6478', 'line-width': 0.8, 'line-opacity': 0.5 } });
      map.addLayer({ id: 'fa-area-fill', type: 'fill', source: 'fa-areas', paint: { 'fill-color': ['get', 'color'], 'fill-opacity': ['case', ['==', ['get', 'picked'], 1], 0.28, ['==', ['get', 'state'], 'draft'], 0.03, 0.14] } });
      map.addLayer({ id: 'fa-area-line', type: 'line', source: 'fa-areas', filter: ['!', ['in', ['get', 'state'], ['literal', ['late', 'draft']]]], paint: { 'line-color': ['get', 'color'], 'line-width': ['case', ['==', ['get', 'picked'], 1], 4, 2.5] } });
      map.addLayer({ id: 'fa-area-dash', type: 'line', source: 'fa-areas', filter: ['in', ['get', 'state'], ['literal', ['late', 'draft']]], paint: { 'line-color': ['get', 'color'], 'line-width': ['case', ['==', ['get', 'picked'], 1], 4, 2.5], 'line-dasharray': [2.5, 1.5] } });
      map.addLayer({ id: 'fa-track-casing', type: 'line', source: 'fa-tracks', layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#ffffff', 'line-width': 5 } });
      map.addLayer({ id: 'fa-track-main', type: 'line', source: 'fa-tracks', filter: ['==', ['get', 'kind'], 'main'], layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#0a4e94', 'line-width': 3 } });
      map.addLayer({ id: 'fa-track-village', type: 'line', source: 'fa-tracks', filter: ['==', ['get', 'kind'], 'village'], layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#d9822b', 'line-width': 3, 'line-dasharray': [2, 1.2] } });
      map.addLayer({ id: 'fa-track-unset', type: 'line', source: 'fa-tracks', filter: ['==', ['get', 'kind'], 'unset'], layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#6b7280', 'line-width': 3 } });
      map.addLayer({ id: 'fa-hoard', type: 'circle', source: 'fa-hoard', paint: { 'circle-radius': 5, 'circle-color': '#7b3fe4', 'circle-stroke-color': '#ffffff', 'circle-stroke-width': 1.5 } });
      map.addLayer({ id: 'fa-spots', type: 'circle', source: 'fa-spots', paint: { 'circle-radius': ['case', ['get', 'inside'], 4.5, 5.5], 'circle-color': ['case', ['get', 'inside'], '#ffffff', '#d9822b'], 'circle-stroke-color': ['case', ['get', 'inside'], '#0f172a', '#ffffff'], 'circle-stroke-width': 1.5 } });
      map.on('click', 'fa-area-fill', (e) => { const id = e.features?.[0]?.properties?.id as string | undefined; if (id) onPickRef.current(id); });
      map.on('mouseenter', 'fa-area-fill', () => { map.getCanvas().style.cursor = 'pointer'; });
      map.on('mouseleave', 'fa-area-fill', () => { map.getCanvas().style.cursor = ''; });
      const pop = new maplibregl.Popup({ closeButton: false, offset: 8 });
      map.on('mouseenter', 'fa-spots', (e) => { const p = e.features?.[0]?.properties; if (!p) return; pop.setLngLat(e.lngLat).setText(`${p.name || p.type} · ${p.person}${p.inside ? '' : ' · outside the area'}`).addTo(map); });
      map.on('mouseleave', 'fa-spots', () => pop.remove());
      map.on('mouseenter', 'fa-hoard', (e) => { const p = e.features?.[0]?.properties; if (!p) return; pop.setLngLat(e.lngLat).setText(`${p.kind}: ${p.place} (${p.status})`).addTo(map); });
      map.on('mouseleave', 'fa-hoard', () => pop.remove());
      setReady((n) => n + 1);
    };
    map.on('style.load', add);
    map.on('load', add);
    if (map.isStyleLoaded()) add();
    // The box can change size after the map is made (the page settling, the list wrapping above it on a narrow screen).
    const ro = new ResizeObserver(() => map.resize());
    ro.observe(box.current);
    return () => { ro.disconnect(); map.remove(); mapRef.current = null; };
  }, []);

  // Areas, routes, spots and hoardings.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const set = (id: string, fc: FC) => (map.getSource(id) as maplibregl.GeoJSONSource | undefined)?.setData(fc);
    set('fa-areas', { type: 'FeatureCollection', features: data.areas.filter((a) => ids.has(a.id) && a.area.length >= 3).map((a) => ({
      type: 'Feature', properties: { id: a.id, state: a.state, color: COLOR[a.state], picked: a.id === picked ? 1 : 0 },
      geometry: { type: 'Polygon', coordinates: [[...a.area, a.area[0]]] },
    })) });
    set('fa-tracks', layers.routes ? { type: 'FeatureCollection', features: data.tracks.filter((t) => ids.has(t.surveyId) && t.points.length > 1).map((t) => ({
      type: 'Feature', properties: { kind: t.main ? 'main' : t.roadType ? 'village' : 'unset' }, geometry: { type: 'LineString', coordinates: t.points.map(([lat, lng]) => [lng, lat]) },
    })) } : EMPTY);
    set('fa-spots', layers.spots ? { type: 'FeatureCollection', features: data.spots.filter((s) => ids.has(s.surveyId)).map((s) => ({
      type: 'Feature', properties: { inside: s.inside, type: s.type, name: s.name ?? '', person: s.person }, geometry: { type: 'Point', coordinates: [s.lng, s.lat] },
    })) } : EMPTY);
    set('fa-hoard', layers.hoardings ? { type: 'FeatureCollection', features: data.hoardings.map((h) => ({
      type: 'Feature', properties: { place: h.place, kind: h.kind, status: h.status }, geometry: { type: 'Point', coordinates: [h.lng, h.lat] },
    })) } : EMPTY);
  }, [data, ids, picked, layers.routes, layers.spots, layers.hoardings, ready]);

  // Panchayat lines, fetched the first time they're asked for.
  const panLoaded = useRef(false);
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const src = map.getSource('fa-pan') as maplibregl.GeoJSONSource | undefined;
    if (!layers.panchayats) { map.setLayoutProperty('fa-pan-line', 'visibility', 'none'); return; }
    map.setLayoutProperty('fa-pan-line', 'visibility', 'visible');
    if (panLoaded.current) return;
    panLoaded.current = true;
    void fetch('/data/panchayat-areas.geojson').then((r) => r.json()).then((fc: FC) => src?.setData(fc)).catch(() => { panLoaded.current = false; });
  }, [layers.panchayats, ready]);

  // Fit: the chosen area, else everything shown.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const b = new maplibregl.LngLatBounds();
    const list = data.areas.filter((a) => (picked ? a.id === picked : ids.has(a.id)));
    list.forEach((a) => a.area.forEach((c) => b.extend(c)));
    if (!b.isEmpty()) map.fitBounds(b, { padding: picked ? { top: 60, bottom: 60, left: 60, right: 380 } : 50, maxZoom: 15, duration: picked ? 500 : 0 });
  }, [picked, ids, data, ready]);

  return <div ref={box} className="fa-map" />;
}
