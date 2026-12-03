'use client';

import { useEffect, useMemo, useRef, useState } from 'react';
import { Camera, Check, Megaphone, MoveRight, Pencil, Users } from 'lucide-react';
import * as maplibregl from '@/lib/geo/maplibre';
import 'maplibre-gl/dist/maplibre-gl.css';
import type { ExpressionSpecification } from 'maplibre-gl';
import { getBasemapStyle } from '@/lib/geo/mapStyle';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, friendlyError, Skeleton, useLoader } from '@/components/crm/ui';
import { SATELLITE } from './FieldMap';
import { circleRing } from './geo';

type Need = 'duplicate' | 'photo' | 'outside' | 'type';
interface Spot {
  id: string; surveyId: string; survey?: string | null; type: string; name?: string | null; roadType?: string | null; note?: string | null;
  lat: number; lng: number; accuracy?: number | null; person: string; agentId: string; takenAt: string; hasPhoto: boolean; outsideM: number;
  reviewState?: string | null; reviewedAt?: string | null; hoardingId?: string | null; contactId?: string | null; duplicates: string[]; needs: Need[];
}
interface Res {
  items: Spot[];
  counts: { needs: number; duplicates: number; photo: number; outside: number; type: number; all: number };
  areas: { id: string; title: string; area: [number, number][] }[];
}
type Filter = 'needs' | Need | 'all';

const NEED_LABEL: Record<Need, string> = { duplicate: 'Possible duplicate', photo: 'No photo', outside: 'Outside area', type: 'Pick a type' };
const FILTERS: { key: Filter; label: string; count: keyof Res['counts'] }[] = [
  { key: 'needs', label: 'Needs a look', count: 'needs' }, { key: 'duplicate', label: 'Possible duplicates', count: 'duplicates' },
  { key: 'photo', label: 'No photo', count: 'photo' }, { key: 'outside', label: 'Outside area', count: 'outside' },
  { key: 'type', label: 'No proper type', count: 'type' }, { key: 'all', label: 'All', count: 'all' },
];
const when = (s: string) => new Date(s).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' });
const far = (m: number) => (m >= 1000 ? `${(m / 1000).toFixed(1)} km` : `${m} m`);

/** A spot's photo, fetched with the signed-in session. */
function Photo({ id, alt, className }: { id: string; alt: string; className?: string }) {
  const [url, setUrl] = useState<string | null>(null);
  useEffect(() => {
    let live = true, u: string | null = null;
    crm.blob(`/api/v1/field-surveys/spots/${id}/photo`).then((b) => { u = URL.createObjectURL(b); if (live) setUrl(u); }).catch(() => undefined);
    return () => { live = false; if (u) URL.revokeObjectURL(u); };
  }, [id]);
  // eslint-disable-next-line @next/next/no-img-element -- a private blob URL
  return url ? <a href={url} target="_blank" rel="noreferrer"><img src={url} alt={alt} className={className} /></a> : <div className={`${className ?? ''} is-loading`}><Camera size={18} aria-hidden /></div>;
}

/**
 * Field mapping → Check spots: the spots that need a look (the same place marked twice, no photo, outside the area,
 * no proper type), with the possible duplicates side by side to merge, a map of where each one is, and bulk actions
 * to approve them or turn them into hoarding places or partners.
 */
export function SpotsReview({ survey: initialSurvey, toast }: { survey?: string | null; toast: (m: string) => void }) {
  const [survey, setSurvey] = useState(initialSurvey ?? '');
  const [filter, setFilter] = useState<Filter>('needs');
  const [picked, setPicked] = useState<string[]>([]);
  const [open, setOpen] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [moving, setMoving] = useState(false);
  const [edit, setEdit] = useState<{ type: string; name: string; note: string } | null>(null);
  const data = useLoader(() => crm.get<Res>(`/api/v1/field-surveys/spots/review${survey ? `?survey=${survey}` : ''}`), [survey]);
  const areaList = useLoader(() => crm.get<{ items: { id: string; title: string }[] }>('/api/v1/field-surveys'), []);
  const d = data.data;

  const rows = useMemo(() => (d?.items ?? []).filter((x) => filter === 'all' ? true : filter === 'needs' ? x.needs.length > 0 : x.needs.includes(filter)), [d, filter]);
  const byId = useMemo(() => new Map((d?.items ?? []).map((x) => [x.id, x])), [d]);
  // The first pair of possible duplicates still to decide.
  const pair = useMemo(() => {
    for (const x of rows) for (const y of x.duplicates) { const o = byId.get(y); if (o) return [x, o] as const; }
    return null;
  }, [rows, byId]);
  const cur = open ? byId.get(open) ?? null : null;

  const act = async (action: string, ids: string[], keep?: string) => {
    setBusy(true);
    try {
      const r = await crm.post<{ done: number; skipped: number }>('/api/v1/field-surveys/spots/act', { action, ids, keep });
      const what = action === 'merge' ? 'Merged' : action === 'approve' ? 'Approved' : action === 'distinct' ? 'Kept as different places' : action === 'hoarding' ? 'Suggested as hoarding places' : 'Added as partner leads';
      toast(`${what}: ${r.done}${r.skipped ? `. ${r.skipped} skipped${action === 'partner' ? ' (no name, or already a partner)' : ' (already done)'}` : ''}.`);
      setPicked([]);
      await data.reload();
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const save = async (body: Record<string, unknown>, id = open) => {
    if (!id) return;
    try { await crm.put(`/api/v1/field-surveys/spots/${id}`, body); toast('Saved.'); setEdit(null); setMoving(false); await data.reload(); }
    catch (e) { toast(friendlyError(e)); }
  };

  if (data.error && !d) return <ErrorBox message={data.error} onRetry={data.reload} />;
  if (!d) return <Skeleton h={600} />;
  const allOn = rows.length > 0 && rows.every((r) => picked.includes(r.id));

  return (
    <div className="sr">
      <div className="sr-bar">
        <div className="crm-chips" role="group" aria-label="Which spots">
          {FILTERS.map((f) => <button key={f.key} type="button" className="crm-chip" aria-pressed={filter === f.key} onClick={() => { setFilter(f.key); setPicked([]); }}>{f.label} ({d.counts[f.count]})</button>)}
        </div>
        <label className="fa-field">Area
          <select className="crm-select" value={survey} onChange={(e) => { setSurvey(e.target.value); setPicked([]); setOpen(null); }}>
            <option value="">All areas</option>
            {(areaList.data?.items ?? []).map((a) => <option key={a.id} value={a.id}>{a.title}</option>)}
          </select>
        </label>
      </div>

      <div className="sr-main">
        <section className="crm-card sr-list" aria-label="Spots">
          {pair && (filter === 'needs' || filter === 'duplicate') && (
            <div className="sr-dup">
              <div className="sr-dup-top"><strong>Looks like the same place, marked twice</strong><span>{Math.round(dist(pair[0], pair[1]))} m apart · both &ldquo;{pair[0].type}&rdquo;</span></div>
              <div className="sr-dup-two">
                {pair.map((x) => (
                  <button key={x.id} type="button" className="sr-dup-one" onClick={() => setOpen(x.id)}>
                    {x.hasPhoto ? <Photo id={x.id} alt={`Photo of ${x.name || x.type}`} className="sr-thumb" /> : <span className="sr-thumb is-none">No photo</span>}
                    <span><strong>{x.name || x.type}</strong><span className="crm-sub">{x.person} · {when(x.takenAt)}</span></span>
                  </button>
                ))}
              </div>
              <div className="sr-act">
                <button type="button" className="crm-btn is-sm" disabled={busy} onClick={() => void act('merge', [pair[0].id, pair[1].id], pair[0].hasPhoto || !pair[1].hasPhoto ? pair[0].id : pair[1].id)}>Merge into one</button>
                <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void act('distinct', [pair[0].id, pair[1].id])}>They&apos;re different</button>
              </div>
            </div>
          )}

          {rows.length === 0 ? <p className="crm-sub" style={{ padding: 16, margin: 0 }}>{filter === 'needs' ? 'Nothing needs a look. Every spot has a photo, a type and is inside its area.' : 'No spots here.'}</p> : (
            <div className="crm-table-wrap">
              <table className="crm-table sr-table">
                <thead><tr>
                  <th scope="col"><input type="checkbox" aria-label="Select all" checked={allOn} onChange={() => setPicked(allOn ? [] : rows.map((r) => r.id))} /></th>
                  <th scope="col">Spot</th><th scope="col">Type</th><th scope="col">By</th><th scope="col">Needs</th>
                </tr></thead>
                <tbody>
                  {rows.map((x) => (
                    <tr key={x.id} className={x.id === open ? 'is-on' : undefined} onClick={() => setOpen(x.id)}>
                      <td onClick={(e) => e.stopPropagation()}><input type="checkbox" aria-label={`Select ${x.name || x.type}`} checked={picked.includes(x.id)} onChange={() => setPicked((p) => (p.includes(x.id) ? p.filter((y) => y !== x.id) : [...p, x.id]))} /></td>
                      <td><strong>{x.name || '—'}</strong><span className="crm-cell-sub" style={{ display: 'block' }}>{survey ? '' : `${x.survey ?? ''} · `}{when(x.takenAt)}</span></td>
                      <td>{x.type}{x.hasPhoto && <Camera size={13} aria-label="has a photo" style={{ marginLeft: 6, verticalAlign: -2 }} />}</td>
                      <td>{x.person}</td>
                      <td>
                        <span className="sr-tags">
                          {x.needs.map((n) => <span key={n} className={`sr-tag is-${n}`}>{n === 'outside' ? `Outside, ${far(x.outsideM)}` : NEED_LABEL[n]}</span>)}
                          {x.hoardingId && <span className="sr-tag is-done">Hoarding place</span>}
                          {x.contactId && <span className="sr-tag is-done">Partner</span>}
                          {!x.needs.length && !x.hoardingId && !x.contactId && <span className="sr-tag is-done">{x.reviewState === 'ok' ? 'Approved' : 'Fine'}</span>}
                        </span>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}

          {picked.length > 0 && (
            <div className="sr-bulk">
              <strong>{picked.length} selected</strong>
              <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void act('approve', picked)}><Check size={14} aria-hidden /> Approve</button>
              {picked.length >= 2 && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void act('merge', picked)}>Merge into one</button>}
              <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void act('hoarding', picked)}><Megaphone size={14} aria-hidden /> Make hoarding places</button>
              <button type="button" className="crm-btn is-sm" disabled={busy} onClick={() => void act('partner', picked)}><Users size={14} aria-hidden /> Add as partners</button>
            </div>
          )}
        </section>

        <section className="sr-mapwrap" aria-label="Spot on the map">
          <SpotsMap spots={rows} areas={d.areas} open={cur} pair={pair ? [pair[0].id, pair[1].id] : null} onOpen={setOpen} moving={moving}
            onMove={(lat, lng) => void save({ lat, lng })} />
          {moving && <div className="fs-map-hint" role="status">Click where the spot really is</div>}
          {cur && (
            <div className="sr-card" role="dialog" aria-label={cur.name || cur.type}>
              {cur.hasPhoto && <Photo key={cur.id} id={cur.id} alt={`Photo of ${cur.name || cur.type}`} className="sr-photo" />}
              <div className="sr-card-body">
                {edit ? (
                  <>
                    <label className="crm-field">Name<input className="crm-input" value={edit.name} maxLength={120} onChange={(e) => setEdit({ ...edit, name: e.target.value })} /></label>
                    <label className="crm-field">Type<input className="crm-input" value={edit.type} maxLength={60} onChange={(e) => setEdit({ ...edit, type: e.target.value })} /></label>
                    <label className="crm-field">Note<textarea className="crm-input" rows={3} maxLength={1000} value={edit.note} onChange={(e) => setEdit({ ...edit, note: e.target.value })} /></label>
                    <div className="sr-act">
                      <button type="button" className="crm-btn is-sm" onClick={() => void save(edit)}>Save</button>
                      <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setEdit(null)}>Cancel</button>
                    </div>
                  </>
                ) : (
                  <>
                    <strong className="sr-card-title">{cur.name || cur.type}</strong>
                    <span className="crm-sub">{cur.type}{cur.roadType ? ` · on a ${cur.roadType.toLowerCase()}` : ''} · {cur.survey}</span>
                    <span className="crm-sub">Marked by {cur.person}, {new Date(cur.takenAt).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' })}{cur.accuracy ? ` · GPS ±${Math.round(cur.accuracy)} m` : ''}</span>
                    {cur.note && <span className="sr-note">{cur.note}</span>}
                    {cur.outsideM > 0 && <span className="fa-card-warn">Marked {far(cur.outsideM)} outside the area. Move the pin in, or approve it as it is.</span>}
                    <div className="sr-act">
                      <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setEdit({ type: cur.type, name: cur.name ?? '', note: cur.note ?? '' })}><Pencil size={14} aria-hidden /> Edit</button>
                      <button type="button" className="crm-btn is-secondary is-sm" aria-pressed={moving} onClick={() => setMoving((m) => !m)}><MoveRight size={14} aria-hidden /> {moving ? 'Cancel move' : 'Move pin'}</button>
                      {cur.reviewState !== 'ok' && <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void act('approve', [cur.id])}><Check size={14} aria-hidden /> Approve</button>}
                    </div>
                  </>
                )}
              </div>
            </div>
          )}
        </section>
      </div>
    </div>
  );
}

function dist(a: { lat: number; lng: number }, b: { lat: number; lng: number }) {
  const dy = (b.lat - a.lat) * 111320, dx = (b.lng - a.lng) * 111320 * Math.cos((a.lat * Math.PI) / 180);
  return Math.hypot(dx, dy);
}

const NEED_COLOR = ['match', ['get', 'need'], 'duplicate', '#d9822b', 'photo', '#b42318', 'outside', '#b42318', 'type', '#0a72d6', '#ffffff'] as unknown as ExpressionSpecification;

function SpotsMap({ spots, areas, open, pair, onOpen, moving, onMove }: {
  spots: Spot[]; areas: Res['areas']; open: Spot | null; pair: [string, string] | null; onOpen: (id: string) => void; moving: boolean; onMove: (lat: number, lng: number) => void;
}) {
  const box = useRef<HTMLDivElement | null>(null);
  const mapRef = useRef<maplibregl.Map | null>(null);
  const [ready, setReady] = useState(0);
  const [sat, setSat] = useState(false);
  const cb = useRef({ onOpen, onMove, moving });
  useEffect(() => { cb.current = { onOpen, onMove, moving }; });

  useEffect(() => {
    if (!box.current) return;
    const map = new maplibregl.Map({ container: box.current, style: sat ? SATELLITE : getBasemapStyle('streets'), center: [87.6, 25.9], zoom: 8, attributionControl: { compact: true } });
    mapRef.current = map;
    map.addControl(new maplibregl.NavigationControl({ showCompass: false }), 'bottom-right');
    let done = false;
    const add = () => {
      if (done) return;
      done = true;
      for (const id of ['sr-areas', 'sr-ring', 'sr-spots']) map.addSource(id, { type: 'geojson', data: { type: 'FeatureCollection', features: [] } });
      map.addLayer({ id: 'sr-area-fill', type: 'fill', source: 'sr-areas', paint: { 'fill-color': '#0a72d6', 'fill-opacity': 0.06 } });
      map.addLayer({ id: 'sr-area-line', type: 'line', source: 'sr-areas', paint: { 'line-color': '#0a72d6', 'line-width': 2.5 } });
      map.addLayer({ id: 'sr-ring', type: 'fill', source: 'sr-ring', paint: { 'fill-color': '#d9822b', 'fill-opacity': 0.15, 'fill-outline-color': '#d9822b' } });
      map.addLayer({ id: 'sr-spots', type: 'circle', source: 'sr-spots', paint: {
        'circle-radius': ['case', ['==', ['get', 'open'], 1], 9, 6], 'circle-color': NEED_COLOR,
        'circle-stroke-color': ['case', ['==', ['get', 'need'], 'none'], '#0f172a', '#ffffff'], 'circle-stroke-width': ['case', ['==', ['get', 'open'], 1], 3, 2],
      } });
      map.on('click', 'sr-spots', (e) => { if (cb.current.moving) return; const id = e.features?.[0]?.properties?.id as string | undefined; if (id) cb.current.onOpen(id); });
      map.on('click', (e) => { if (cb.current.moving) cb.current.onMove(Number(e.lngLat.lat.toFixed(6)), Number(e.lngLat.lng.toFixed(6))); });
      map.on('mouseenter', 'sr-spots', () => { map.getCanvas().style.cursor = 'pointer'; });
      map.on('mouseleave', 'sr-spots', () => { map.getCanvas().style.cursor = ''; });
      setReady((n) => n + 1);
    };
    map.on('style.load', add);
    map.on('load', add);
    if (map.isStyleLoaded()) add();
    const ro = new ResizeObserver(() => map.resize());
    ro.observe(box.current);
    return () => { ro.disconnect(); map.remove(); mapRef.current = null; };
  }, [sat]);

  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const set = (id: string, fc: GeoJSON.FeatureCollection) => (map.getSource(id) as maplibregl.GeoJSONSource | undefined)?.setData(fc);
    set('sr-areas', { type: 'FeatureCollection', features: areas.filter((a) => a.area.length >= 3).map((a) => ({ type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: [[...a.area, a.area[0]]] } })) });
    set('sr-spots', { type: 'FeatureCollection', features: spots.map((s) => ({ type: 'Feature', properties: { id: s.id, need: s.needs[0] ?? 'none', open: s.id === open?.id ? 1 : 0 }, geometry: { type: 'Point', coordinates: [s.lng, s.lat] } })) });
    const c = open && open.duplicates.length ? open : pair ? spots.find((s) => s.id === pair[0]) : null;
    set('sr-ring', { type: 'FeatureCollection', features: c ? [{ type: 'Feature', properties: {}, geometry: { type: 'Polygon', coordinates: [[...circleRing([c.lng, c.lat], 30), circleRing([c.lng, c.lat], 30)[0]]] } }] : [] });
  }, [spots, areas, open, pair, ready]);

  // Fit to the open spot, else to everything.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    if (open) { map.flyTo({ center: [open.lng, open.lat], zoom: Math.min(16, Math.max(map.getZoom(), 15)), duration: 500 }); return; }
    const b = new maplibregl.LngLatBounds();
    areas.forEach((a) => a.area.forEach((p) => b.extend(p)));
    spots.forEach((s) => b.extend([s.lng, s.lat]));
    if (!b.isEmpty()) map.fitBounds(b, { padding: 60, maxZoom: 16, duration: 0 });
  }, [open, areas, spots, ready]);

  return (
    <>
      <div ref={box} className="fa-map" />
      <div className="fs-map-tools">
        <button type="button" className="crm-chip" aria-pressed={!sat} onClick={() => setSat(false)}>Map</button>
        <button type="button" className="crm-chip" aria-pressed={sat} onClick={() => setSat(true)}>Satellite</button>
      </div>
      <div className="fa-legend sr-legend" aria-label="Map key">
        <span><em style={{ background: '#d9822b' }} />Possible duplicate (30 m ring)</span>
        <span><em style={{ background: '#b42318' }} />No photo, or outside the area</span>
        <span><em style={{ background: '#0a72d6' }} />Needs a type</span>
        <span><em style={{ background: '#fff', boxShadow: '0 0 0 1.5px #0f172a' }} />Fine</span>
      </div>
    </>
  );
}
