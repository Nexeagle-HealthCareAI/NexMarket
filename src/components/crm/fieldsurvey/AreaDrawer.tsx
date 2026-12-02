'use client';

import { useEffect, useMemo, useRef, useState } from 'react';
import { Circle, FileUp, Hand, MapPinned, Route, Scissors, Square, Trash2, Undo2 } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError } from '@/components/crm/ui';
import FieldMap from './FieldMap';
import { areaKm2, circleRing, outline, panchayatRings, parseAreaFile, rectRing, simplify, splitEvenly, stripAlong, type Ring } from './geo';
import type { Person } from './shared';

export interface Zone { agentId: string; name: string; ring: Ring }
type Tool = 'hand' | 'rect' | 'circle' | 'pick' | 'road';

interface Inside {
  km2: number; squares: number; hoardings: number; partners: number;
  panchayats: { id: string; name: string; block: string; district: string }[];
  partnersByRole: { role: string; count: number }[];
  overlaps: { id: string; title: string; km2: number; area: Ring }[];
}

export const ZONE_COLORS = ['#0a72d6', '#7b3fe4', '#d9822b', '#0b6b4a', '#c2185b', '#0e7490', '#6d4c41', '#455a64'];
const ROLE: Record<string, string> = { asha_worker: 'ASHA', rmp_doctor: 'RMP', medicine_shop: 'chemist', ward_member: 'ward member', prominent_person: 'other' };

const TOOLS: { key: Tool; label: string; icon: typeof Hand; hint: string }[] = [
  { key: 'hand', label: 'Draw by hand', icon: Hand, hint: '' },
  { key: 'rect', label: 'Rectangle', icon: Square, hint: 'Click one corner of the rectangle, then the opposite corner' },
  { key: 'circle', label: 'Circle around a place', icon: Circle, hint: 'Set how far around, then click the middle (a camp, a market)' },
  { key: 'pick', label: 'Pick panchayats', icon: MapPinned, hint: 'Click panchayats to add or take them out; the area becomes their outer border' },
  { key: 'road', label: 'Along a road', icon: Route, hint: 'Click along the road, then press "Make the strip"' },
];

/**
 * Drawing an area for a field survey: by hand, as a rectangle, a circle around a place, by picking panchayats, as a
 * strip along a road, or from a KML / GeoJSON file. Beside the map: what the area holds (size, panchayats, hoardings and
 * partners already there, other open areas it overlaps) and the split into zones, one per person.
 */
export function AreaDrawer({ area, onArea, zones, onZones, people, assignees, surveyId, fitKey }: {
  area: Ring; onArea: (a: Ring) => void;
  zones: Zone[]; onZones: (z: Zone[]) => void;
  people: Person[]; assignees: string[]; surveyId: string | null; fitKey: string;
}) {
  const [tool, setTool] = useState<Tool>('hand');
  const [rectStart, setRectStart] = useState<[number, number] | null>(null);
  const [radiusKm, setRadiusKm] = useState(3);
  const [road, setRoad] = useState<Ring>([]);
  const [widthM, setWidthM] = useState(500);
  const [pans, setPans] = useState<GeoJSON.FeatureCollection | null>(null);
  const [picked, setPicked] = useState<string[]>([]);
  const [note, setNote] = useState<string | null>(null);
  const [inside, setInside] = useState<Inside | null>(null);
  const [dir, setDir] = useState<'ns' | 'ew'>('ns');
  const [history, setHistory] = useState<Ring[]>([]);
  const file = useRef<HTMLInputElement | null>(null);

  const put = (a: Ring, why?: string) => { setHistory((h) => [...h.slice(-19), area]); onArea(a); setNote(why ?? null); };
  const undo = () => { const h = [...history]; const prev = h.pop(); setHistory(h); if (prev) onArea(prev); };

  // Panchayat borders, fetched the first time "Pick panchayats" is used.
  useEffect(() => {
    if (tool !== 'pick' || pans) return;
    let live = true;
    void fetch('/data/panchayat-areas.geojson').then((r) => r.json()).then((fc: GeoJSON.FeatureCollection) => { if (live) setPans(fc); }).catch(() => { if (live) setNote('Panchayat borders could not be loaded. Try again.'); });
    return () => { live = false; };
  }, [tool, pans]);

  // What's inside, a moment after the area stops changing.
  useEffect(() => {
    if (area.length < 3) { const t = setTimeout(() => setInside(null), 0); return () => clearTimeout(t); }
    const t = setTimeout(() => {
      crm.post<Inside>('/api/v1/field-surveys/inside', { area, except: surveyId }).then(setInside).catch((e) => setNote(friendlyError(e)));
    }, 600);
    return () => clearTimeout(t);
  }, [area, surveyId]);

  const pickTool = (t: Tool) => { setTool(t); setRectStart(null); setRoad([]); };
  const onPoint = (p: [number, number]) => {
    if (tool === 'rect') {
      if (!rectStart) { setRectStart(p); return; }
      put(rectRing(rectStart, p)); setRectStart(null); setTool('hand');
    } else if (tool === 'circle') {
      put(circleRing(p, radiusKm * 1000), `A circle of ${radiusKm} km around the point you clicked. Drag its corners to change it.`); setTool('hand');
    } else if (tool === 'road') {
      setRoad((r) => [...r, p]);
    }
  };
  const makeStrip = () => {
    if (road.length < 2) return;
    put(simplify(stripAlong(road, widthM), 5), `A strip ${widthM} m wide along the road you clicked.`);
    setRoad([]); setTool('hand');
  };
  const togglePan = (id: string) => {
    if (!pans) return;
    const next = picked.includes(id) ? picked.filter((x) => x !== id) : [...picked, id];
    setPicked(next);
    if (!next.length) { put([]); return; }
    const rings = pans.features.filter((f) => next.includes(String(f.properties?.id))).flatMap((f) => panchayatRings(f.geometry));
    const o = outline(rings);
    const names = pans.features.filter((f) => next.includes(String(f.properties?.id))).map((f) => String(f.properties?.name));
    put(simplify(o.ring, 10), o.exact ? `Outer border of ${names.join(', ')}.` : `${names.join(', ')}: their borders don't meet exactly, so the area is the tightest outline around all of them. Drag corners to tidy it.`);
  };
  const importFile = async (f: File) => {
    try {
      const ring = parseAreaFile(f.name, await f.text());
      if (!ring) { setNote('No area (polygon) found in that file.'); return; }
      put(ring, `From ${f.name}: ${ring.length} corners.`);
    } catch { setNote('That file could not be read. Use a .kml or .geojson file.'); }
  };

  const named = (id: string) => people.find((p) => p.agentId === id);
  const split = () => {
    const n = Math.max(1, assignees.length);
    const parts = splitEvenly(area, n, dir);
    onZones(parts.map((z, i) => ({ agentId: assignees[i] ?? '', name: z.name, ring: z.ring })));
  };
  const zoneShapes = useMemo(() => zones.map((z, i) => ({ ring: z.ring, color: ZONE_COLORS[i % ZONE_COLORS.length], label: `${z.name}${z.agentId ? ` · ${named(z.agentId)?.name ?? ''}` : ''}` })),
    // eslint-disable-next-line react-hooks/exhaustive-deps -- names only change with the people list
    [zones, people]);

  const hint = tool === 'hand' ? undefined
    : tool === 'rect' ? (rectStart ? 'Now click the opposite corner' : TOOLS[1].hint)
    : tool === 'road' ? (road.length ? `${road.length} points along the road. Keep clicking, then press "Make the strip"` : TOOLS[4].hint)
    : TOOLS.find((t) => t.key === tool)?.hint ?? null;
  const km2 = areaKm2(area);
  const guide = tool === 'road' ? road : tool === 'rect' && rectStart ? [rectStart] : undefined;

  return (
    <div className="ad">
      <div className="ad-map">
        <FieldMap area={area} onArea={(a) => put(a)} tool={tool === 'hand' ? 'corners' : tool === 'pick' ? 'pick' : 'click'} onPoint={onPoint}
          guide={guide} zones={zoneShapes} pans={tool === 'pick' ? pans : null} pickedPans={picked} onPan={togglePan}
          others={(inside?.overlaps ?? []).map((o) => ({ title: o.title, ring: o.area }))} height={620} fitKey={fitKey} hint={hint}>
          <div className="ad-tools" role="toolbar" aria-label="Drawing tools">
            {TOOLS.map((t) => (
              <button key={t.key} type="button" className="ad-tool" aria-pressed={tool === t.key} onClick={() => pickTool(t.key)}><t.icon size={15} aria-hidden /> {t.label}</button>
            ))}
            <button type="button" className="ad-tool" onClick={() => file.current?.click()}><FileUp size={15} aria-hidden /> Import KML / GeoJSON</button>
            <input ref={file} type="file" accept=".kml,.geojson,.json,application/vnd.google-earth.kml+xml,application/geo+json" hidden
              onChange={(e) => { const f = e.target.files?.[0]; if (f) void importFile(f); e.target.value = ''; }} />
            {tool === 'circle' && (
              <label className="ad-opt">How far around
                <select className="crm-select" value={radiusKm} onChange={(e) => setRadiusKm(Number(e.target.value))}>
                  {[0.5, 1, 2, 3, 5, 8, 10].map((r) => <option key={r} value={r}>{r} km</option>)}
                </select>
              </label>
            )}
            {tool === 'road' && (
              <>
                <label className="ad-opt">Width
                  <select className="crm-select" value={widthM} onChange={(e) => setWidthM(Number(e.target.value))}>
                    {[200, 300, 500, 1000, 2000].map((w) => <option key={w} value={w}>{w >= 1000 ? `${w / 1000} km` : `${w} m`}</option>)}
                  </select>
                </label>
                <button type="button" className="crm-btn is-sm" disabled={road.length < 2} onClick={makeStrip}>Make the strip</button>
              </>
            )}
            <span className="ad-sep" />
            <button type="button" className="ad-tool" disabled={!history.length} onClick={undo}><Undo2 size={15} aria-hidden /> Undo</button>
            <button type="button" className="ad-tool" disabled={!area.length} onClick={() => { put([]); setPicked([]); onZones([]); }}><Trash2 size={15} aria-hidden /> Start again</button>
          </div>
        </FieldMap>
        {note && <p className="crm-sub ad-note" role="status">{note}</p>}
      </div>

      <aside className="ad-side">
        <section className="ad-box" aria-labelledby="ad-in">
          <h3 id="ad-in" className="ad-h">What&apos;s inside</h3>
          {area.length < 3 ? <p className="crm-sub" style={{ margin: 0 }}>Draw the area to see its size, the panchayats in it and what is already there.</p> : (
            <>
              <div className="ad-nums">
                <span>Size<strong>{(inside?.km2 ?? km2).toFixed(1)} km²</strong></span>
                <span>Squares<strong>{inside?.squares ?? '…'}</strong></span>
                <span>Panchayats<strong>{inside?.panchayats.length ?? '…'}</strong></span>
              </div>
              {inside && inside.panchayats.length > 0 && <span className="ad-line">{inside.panchayats.slice(0, 8).map((p) => p.name).join(', ')}{inside.panchayats.length > 8 ? ` and ${inside.panchayats.length - 8} more` : ''}</span>}
              {inside && <span className="ad-line">{inside.hoardings} {inside.hoardings === 1 ? 'hoarding' : 'hoardings'} and {inside.partners} {inside.partners === 1 ? 'partner' : 'partners'} already here{inside.partnersByRole.length ? ` (${inside.partnersByRole.slice(0, 4).map((r) => `${r.count} ${ROLE[r.role] ?? r.role}`).join(', ')})` : ''}</span>}
              {inside?.overlaps.map((o) => <span key={o.id} className="ad-warn">Overlaps {o.title} by about {o.km2} km² (shown in grey)</span>)}
              <span className="crm-sub">Squares are about 250 m a side; the map of walked and missed squares uses them.</span>
            </>
          )}
        </section>

        <section className="ad-box" aria-labelledby="ad-z">
          <div className="ad-zhead">
            <h3 id="ad-z" className="ad-h">Zones and who walks them</h3>
            {zones.length > 0 && <button type="button" className="wa-link" onClick={() => onZones([])}>Remove zones</button>}
          </div>
          {assignees.length < 2 ? <p className="crm-sub" style={{ margin: 0 }}>Pick two or more people below to split the area between them, one zone each. With one person, they walk the whole area.</p> : area.length < 3 ? <p className="crm-sub" style={{ margin: 0 }}>Draw the area first.</p> : (
            <>
              <div className="ad-split">
                <label className="ad-opt">Cut
                  <select className="crm-select" value={dir} onChange={(e) => setDir(e.target.value as 'ns' | 'ew')}>
                    <option value="ns">North to south</option>
                    <option value="ew">West to east</option>
                  </select>
                </label>
                <button type="button" className="crm-btn is-secondary is-sm" onClick={split}><Scissors size={14} aria-hidden /> {zones.length ? 'Split again' : `Split evenly into ${assignees.length}`}</button>
              </div>
              {zones.map((z, i) => {
                const p = named(z.agentId);
                return (
                  <div key={i} className="ad-zone">
                    <div className="ad-zone-top">
                      <i style={{ background: ZONE_COLORS[i % ZONE_COLORS.length] }} aria-hidden />
                      <input className="crm-input" aria-label={`Name of zone ${i + 1}`} value={z.name} maxLength={60} onChange={(e) => onZones(zones.map((x, j) => (j === i ? { ...x, name: e.target.value } : x)))} />
                      <span className="crm-sub">{areaKm2(z.ring).toFixed(1)} km²</span>
                    </div>
                    <select className="crm-select" aria-label={`Who walks ${z.name}`} value={z.agentId} onChange={(e) => onZones(zones.map((x, j) => (j === i ? { ...x, agentId: e.target.value } : x)))}>
                      <option value="">Nobody yet</option>
                      {assignees.map((a) => <option key={a} value={a}>{named(a)?.name ?? a}</option>)}
                    </select>
                    {p && <span className="crm-sub">{p.openAreas ? `${p.openAreas} other open ${p.openAreas === 1 ? 'area' : 'areas'}` : 'No other open areas'}{p.kmWeek ? ` · walked ${p.kmWeek} km this week` : ''}</span>}
                  </div>
                );
              })}
              {zones.length > 0 && new Set(zones.map((z) => z.agentId).filter(Boolean)).size < zones.filter((z) => z.agentId).length && <span className="ad-warn">One person has two zones; each person can have one.</span>}
              {zones.length === 0 && <p className="crm-sub" style={{ margin: 0 }}>Each person gets an equal share of the area and sees only their own zone outlined in the app.</p>}
            </>
          )}
        </section>
      </aside>
    </div>
  );
}
