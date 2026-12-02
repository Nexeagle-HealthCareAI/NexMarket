'use client';

import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Maximize2, Minimize2 } from 'lucide-react';
import * as maplibregl from '@/lib/geo/maplibre';
import 'maplibre-gl/dist/maplibre-gl.css';
import type { StyleSpecification } from 'maplibre-gl';
import { getBasemapStyle } from '@/lib/geo/mapStyle';

export interface FieldTrack { id: string; color: string; points: [number, number][] }
export interface FieldSpot { id: string; lat: number; lng: number; color: string; title: string }
export interface FieldZone { ring: [number, number][]; color: string; label: string }

const CENTER: [number, number] = [87.95, 26.1];
type FC = GeoJSON.FeatureCollection;
const empty: FC = { type: 'FeatureCollection', features: [] };

/** Esri World Imagery (free to show with attribution): roofs, chowks and lanes are visible when drawing the area. */
export const SATELLITE: StyleSpecification = {
  version: 8,
  glyphs: 'https://tiles.openfreemap.org/fonts/{fontstack}/{range}.pbf',
  sources: {
    sat: { type: 'raster', tiles: ['https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}'], tileSize: 256, maxzoom: 19, attribution: 'Imagery © Esri' },
  },
  layers: [{ id: 'sat', type: 'raster', source: 'sat' }],
};

/** Plain OpenStreetMap pictures: the fallback when the main map style can't be fetched. */
const OSM: StyleSpecification = {
  version: 8,
  sources: { osm: { type: 'raster', tiles: ['https://tile.openstreetmap.org/{z}/{x}/{y}.png'], tileSize: 256, maxzoom: 19, attribution: '© OpenStreetMap' } },
  layers: [{ id: 'osm', type: 'raster', source: 'osm' }],
};

function areaGeo(ring: [number, number][]): FC {
  if (ring.length < 2) return empty;
  const closed = ring.length >= 3 ? [...ring, ring[0]] : ring;
  return {
    type: 'FeatureCollection',
    features: [
      ...(ring.length >= 3 ? [{ type: 'Feature' as const, properties: {}, geometry: { type: 'Polygon' as const, coordinates: [closed] } }] : []),
      { type: 'Feature' as const, properties: {}, geometry: { type: 'LineString' as const, coordinates: closed } },
    ],
  };
}

/**
 * The map for occasional field surveys. With `onArea` it is a drawing map: corners can be dragged, a small dot between
 * two corners adds a corner there, and (with the `corners` tool) a click adds a corner at the end. Other tools hand each
 * click to `onPoint` instead (rectangle, circle, road). It can also show zones, a guide line while drawing, panchayat
 * borders to pick from, other areas (to see overlaps), and the traced routes and marked spots. The button at the top
 * right fills the whole screen with the map; whatever is passed as children stays on top of it.
 */
export default function FieldMap({
  area, onArea, tool = 'corners', onPoint, guide, zones = [], pans, pickedPans = [], onPan, others = [],
  tracks = [], spots = [], onSpot, height = 520, fitKey, children, hint,
}: {
  area: [number, number][];
  /** Draw mode when given. */
  onArea?: (ring: [number, number][]) => void;
  tool?: 'corners' | 'click' | 'pick';
  onPoint?: (p: [number, number]) => void;
  guide?: [number, number][];
  zones?: FieldZone[];
  pans?: FC | null;
  pickedPans?: string[];
  onPan?: (id: string) => void;
  others?: { title: string; ring: [number, number][] }[];
  tracks?: FieldTrack[];
  spots?: FieldSpot[];
  onSpot?: (id: string) => void;
  height?: number;
  /** Re-fit the view when this changes. */
  fitKey?: string;
  children?: ReactNode;
  /** Replaces the drawing hint at the top. */
  hint?: string | null;
}) {
  const boxRef = useRef<HTMLDivElement | null>(null);
  const mapRef = useRef<maplibregl.Map | null>(null);
  const [ready, setReady] = useState(0);
  const [sat, setSat] = useState(false);
  const [full, setFull] = useState(false);
  const cornersRef = useRef<maplibregl.Marker[]>([]);
  const spotMarkers = useRef<maplibregl.Marker[]>([]);
  const areaRef = useRef(area);
  const onAreaRef = useRef(onArea);
  const onSpotRef = useRef(onSpot);
  const toolRef = useRef(tool);
  const onPointRef = useRef(onPoint);
  const onPanRef = useRef(onPan);
  useEffect(() => { areaRef.current = area; onAreaRef.current = onArea; onSpotRef.current = onSpot; toolRef.current = tool; onPointRef.current = onPoint; onPanRef.current = onPan; });

  // Esc leaves full screen.
  useEffect(() => {
    if (!full) return;
    const k = (e: KeyboardEvent) => { if (e.key === 'Escape') setFull(false); };
    window.addEventListener('keydown', k);
    return () => window.removeEventListener('keydown', k);
  }, [full]);

  // Create the map (and re-create the layers when the base style changes).
  useEffect(() => {
    if (!boxRef.current) return;
    const box = boxRef.current;
    const map = new maplibregl.Map({ container: box, style: sat ? SATELLITE : getBasemapStyle('streets'), center: CENTER, zoom: 8, attributionControl: { compact: true },
      // A click still counts when the hand moves a little between press and release (the default of 3px loses clicks on trackpads).
      clickTolerance: 12 });
    // When drawing, a double click would zoom in and drop two corners on one spot.
    if (onAreaRef.current) map.doubleClickZoom.disable();
    mapRef.current = map;
    map.addControl(new maplibregl.NavigationControl({ showCompass: false }), 'bottom-right');
    let styled = false, fellBack = false;
    // Layers go on every style load (the style can be swapped for the fallback below).
    const addLayers = () => {
      styled = true;
      if (map.getSource('fs-area')) return;
      for (const id of ['fs-pans', 'fs-others', 'fs-zones', 'fs-area', 'fs-guide', 'fs-tracks']) map.addSource(id, { type: 'geojson', data: empty });
      map.addLayer({ id: 'fs-pans-fill', type: 'fill', source: 'fs-pans', paint: { 'fill-color': ['case', ['==', ['get', 'picked'], 1], '#0a72d6', '#ffffff'], 'fill-opacity': ['case', ['==', ['get', 'picked'], 1], 0.28, 0.01] } });
      map.addLayer({ id: 'fs-pans-line', type: 'line', source: 'fs-pans', paint: { 'line-color': '#5a6478', 'line-width': 1, 'line-opacity': 0.7 } });
      map.addLayer({ id: 'fs-others-fill', type: 'fill', source: 'fs-others', paint: { 'fill-color': '#8a94a6', 'fill-opacity': 0.12 } });
      map.addLayer({ id: 'fs-others-line', type: 'line', source: 'fs-others', paint: { 'line-color': '#5a6478', 'line-width': 1.5, 'line-dasharray': [1, 1] } });
      map.addLayer({ id: 'fs-zones-fill', type: 'fill', source: 'fs-zones', paint: { 'fill-color': ['get', 'color'], 'fill-opacity': 0.18 } });
      map.addLayer({ id: 'fs-zones-line', type: 'line', source: 'fs-zones', paint: { 'line-color': ['get', 'color'], 'line-width': 2 } });
      // Zone names need the style's fonts (the plain fallback map has none).
      if (map.getStyle().glyphs) map.addLayer({ id: 'fs-zones-label', type: 'symbol', source: 'fs-zones', layout: { 'text-field': ['get', 'label'], 'text-size': 13, 'text-font': ['Noto Sans Bold'] }, paint: { 'text-color': '#0f172a', 'text-halo-color': '#ffffff', 'text-halo-width': 2 } });
      map.addLayer({ id: 'fs-area-fill', type: 'fill', source: 'fs-area', filter: ['==', ['geometry-type'], 'Polygon'], paint: { 'fill-color': '#0a72d6', 'fill-opacity': 0.08 } });
      map.addLayer({ id: 'fs-area-line', type: 'line', source: 'fs-area', filter: ['==', ['geometry-type'], 'LineString'], paint: { 'line-color': '#0a72d6', 'line-width': 2.5, 'line-dasharray': [2, 1.5] } });
      map.addLayer({ id: 'fs-guide-line', type: 'line', source: 'fs-guide', paint: { 'line-color': '#d9822b', 'line-width': 3, 'line-dasharray': [1.5, 1] } });
      map.addLayer({ id: 'fs-guide-pts', type: 'circle', source: 'fs-guide', filter: ['==', ['geometry-type'], 'Point'], paint: { 'circle-radius': 5, 'circle-color': '#d9822b', 'circle-stroke-color': '#fff', 'circle-stroke-width': 2 } });
      map.addLayer({ id: 'fs-tracks-casing', type: 'line', source: 'fs-tracks', layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': '#ffffff', 'line-width': 7 } });
      map.addLayer({ id: 'fs-tracks', type: 'line', source: 'fs-tracks', layout: { 'line-cap': 'round', 'line-join': 'round' }, paint: { 'line-color': ['get', 'color'], 'line-width': 4 } });
      setReady((n) => n + 1);
    };
    // Whichever comes first: some base maps finish loading before 'style.load' can be heard.
    map.on('style.load', addLayers);
    map.on('load', addLayers);
    if (map.isStyleLoaded()) addLayers();
    map.on('error', () => { if (!styled && !fellBack) { fellBack = true; map.setStyle(OSM); } });
    map.on('click', (e) => {
      const p: [number, number] = [Number(e.lngLat.lng.toFixed(6)), Number(e.lngLat.lat.toFixed(6))];
      if (toolRef.current === 'pick') {
        const f = map.getLayer('fs-pans-fill') ? map.queryRenderedFeatures(e.point, { layers: ['fs-pans-fill'] })[0] : undefined;
        const id = f?.properties?.id as string | undefined;
        if (id) onPanRef.current?.(id);
        return;
      }
      if (toolRef.current === 'click') { onPointRef.current?.(p); return; }
      const cb = onAreaRef.current;
      if (cb) cb([...areaRef.current, p]);
    });
    const ro = new ResizeObserver(() => map.resize());
    ro.observe(box);
    return () => { ro.disconnect(); cornersRef.current.forEach((m) => m.remove()); spotMarkers.current.forEach((m) => m.remove()); map.remove(); mapRef.current = null; };
  }, [sat]);

  // Area, corner handles, and the small dots between corners that add one there.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    (map.getSource('fs-area') as maplibregl.GeoJSONSource | undefined)?.setData(areaGeo(area));
    cornersRef.current.forEach((m) => m.remove());
    cornersRef.current = [];
    if (!onArea) return;
    // Hundreds of handles slow the map down; big imported shapes are moved as a whole by redrawing instead.
    if (area.length > 150) return;
    area.forEach((c, i) => {
      const el = document.createElement('div');
      el.className = 'fs-corner';
      el.textContent = String(i + 1);
      el.title = 'Drag to move this corner';
      const m = new maplibregl.Marker({ element: el, draggable: true }).setLngLat(c).addTo(map);
      m.on('dragend', () => {
        const p = m.getLngLat();
        const next = [...areaRef.current];
        next[i] = [Number(p.lng.toFixed(6)), Number(p.lat.toFixed(6))];
        onAreaRef.current?.(next);
      });
      el.addEventListener('click', (ev) => ev.stopPropagation());
      cornersRef.current.push(m);
    });
    if (area.length >= 3) area.forEach((c, i) => {
      const n = area[(i + 1) % area.length];
      const el = document.createElement('button');
      el.type = 'button';
      el.className = 'fs-mid';
      el.title = 'Add a corner here';
      el.setAttribute('aria-label', `Add a corner between ${i + 1} and ${((i + 1) % area.length) + 1}`);
      el.addEventListener('click', (ev) => {
        ev.stopPropagation();
        const next = [...areaRef.current];
        next.splice(i + 1, 0, [Number(((c[0] + n[0]) / 2).toFixed(6)), Number(((c[1] + n[1]) / 2).toFixed(6))]);
        onAreaRef.current?.(next);
      });
      cornersRef.current.push(new maplibregl.Marker({ element: el }).setLngLat([(c[0] + n[0]) / 2, (c[1] + n[1]) / 2]).addTo(map));
    });
  }, [area, onArea, ready]);

  // Zones, guide line, panchayats, other areas.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const set = (id: string, fc: FC) => (map.getSource(id) as maplibregl.GeoJSONSource | undefined)?.setData(fc);
    set('fs-zones', { type: 'FeatureCollection', features: zones.filter((z) => z.ring.length >= 3).map((z) => ({ type: 'Feature', properties: { color: z.color, label: z.label }, geometry: { type: 'Polygon', coordinates: [[...z.ring, z.ring[0]]] } })) });
    set('fs-guide', { type: 'FeatureCollection', features: guide && guide.length ? [
      ...(guide.length > 1 ? [{ type: 'Feature' as const, properties: {}, geometry: { type: 'LineString' as const, coordinates: guide } }] : []),
      ...guide.map((p) => ({ type: 'Feature' as const, properties: {}, geometry: { type: 'Point' as const, coordinates: p } })),
    ] : [] });
    set('fs-others', { type: 'FeatureCollection', features: others.filter((o) => o.ring.length >= 3).map((o) => ({ type: 'Feature', properties: { title: o.title }, geometry: { type: 'Polygon', coordinates: [[...o.ring, o.ring[0]]] } })) });
    const picked = new Set(pickedPans);
    set('fs-pans', pans ? { type: 'FeatureCollection', features: pans.features.map((f) => ({ ...f, properties: { ...f.properties, picked: picked.has(String(f.properties?.id)) ? 1 : 0 } })) } : empty);
  }, [zones, guide, pans, pickedPans, others, ready]);

  // Routes and spots.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    (map.getSource('fs-tracks') as maplibregl.GeoJSONSource | undefined)?.setData({
      type: 'FeatureCollection',
      features: tracks.filter((t) => t.points.length > 1).map((t) => ({ type: 'Feature', properties: { color: t.color }, geometry: { type: 'LineString', coordinates: t.points.map(([lat, lng]) => [lng, lat]) } })),
    });
    spotMarkers.current.forEach((m) => m.remove());
    spotMarkers.current = spots.map((s) => {
      const el = document.createElement('button');
      el.type = 'button';
      el.className = 'fs-spot';
      el.style.background = s.color;
      el.title = s.title;
      el.setAttribute('aria-label', s.title);
      el.addEventListener('click', (ev) => { ev.stopPropagation(); onSpotRef.current?.(s.id); });
      return new maplibregl.Marker({ element: el }).setLngLat([s.lng, s.lat]).addTo(map);
    });
  }, [tracks, spots, ready]);

  // Fit to what there is to see.
  useEffect(() => {
    const map = mapRef.current;
    if (!map || !ready) return;
    const b = new maplibregl.LngLatBounds();
    let any = false;
    areaRef.current.forEach((c) => { b.extend(c); any = true; });
    tracks.forEach((t) => t.points.forEach(([lat, lng]) => { b.extend([lng, lat]); any = true; }));
    spots.forEach((s) => { b.extend([s.lng, s.lat]); any = true; });
    if (any) map.fitBounds(b, { padding: 50, maxZoom: 16, duration: 0 });
    // eslint-disable-next-line react-hooks/exhaustive-deps -- only when the caller says the subject changed (and once the map is ready)
  }, [fitKey, ready]);

  const defaultHint = onArea && tool === 'corners'
    ? area.length === 0 ? 'Click the map to place the first corner of the area' : area.length < 3 ? `Corner ${area.length} placed. Click to place corner ${area.length + 1}` : `${area.length} corners. Click to add one at the end, a small dot to add one between, or drag a corner`
    : null;
  const shownHint = hint === undefined ? defaultHint : hint;

  return (
    <div className={`fs-map${onArea ? ' is-draw' : ''}${full ? ' is-full' : ''}`} style={full ? undefined : { height }}>
      <div ref={boxRef} className="fs-map-box" />
      <div className="fs-map-tools">
        <button type="button" className="crm-chip" aria-pressed={!sat} onClick={() => setSat(false)}>Map</button>
        <button type="button" className="crm-chip" aria-pressed={sat} onClick={() => setSat(true)}>Satellite</button>
      </div>
      <button type="button" className="crm-btn is-secondary is-sm fs-map-full" onClick={() => setFull((f) => !f)} aria-pressed={full}>
        {full ? <><Minimize2 size={15} aria-hidden /> Exit full screen</> : <><Maximize2 size={15} aria-hidden /> Full screen</>}
      </button>
      {shownHint && <div className="fs-map-hint" role="status">{shownHint}</div>}
      {children}
    </div>
  );
}
