/**
 * Small geometry helpers for drawing field-mapping areas in the browser. Rings are [lng, lat] corners, not closed
 * (the first corner is not repeated at the end). Distances use a flat-earth approximation, which is accurate enough
 * for areas of a few tens of kilometres.
 */

export type Ring = [number, number][];

const R = 6371000;
const rad = (d: number) => (d * Math.PI) / 180;
const round = (v: number) => Number(v.toFixed(6));

export function meters(a: [number, number], b: [number, number]) {
  const dLat = rad(b[1] - a[1]), dLng = rad(b[0] - a[0]);
  const h = Math.sin(dLat / 2) ** 2 + Math.cos(rad(a[1])) * Math.cos(rad(b[1])) * Math.sin(dLng / 2) ** 2;
  return 2 * R * Math.asin(Math.min(1, Math.sqrt(h)));
}

/** Size in square kilometres. */
export function areaKm2(ring: Ring) {
  if (ring.length < 3) return 0;
  const lat0 = rad(ring.reduce((s, p) => s + p[1], 0) / ring.length);
  const kx = 111.32 * Math.cos(lat0), ky = 110.574;
  let sum = 0;
  for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) sum += ring[j][0] * kx * ring[i][1] * ky - ring[i][0] * kx * ring[j][1] * ky;
  return Math.abs(sum) / 2;
}

export function inside(ring: Ring, lng: number, lat: number) {
  if (ring.length < 3) return false;
  let r = false;
  for (let i = 0, j = ring.length - 1; i < ring.length; j = i++) {
    const [xi, yi] = ring[i], [xj, yj] = ring[j];
    if (yi > lat !== yj > lat && lng < ((xj - xi) * (lat - yi)) / (yj - yi + 1e-12) + xi) r = !r;
  }
  return r;
}

/** A rectangle from two opposite corners. */
export function rectRing(a: [number, number], b: [number, number]): Ring {
  return [[a[0], a[1]], [b[0], a[1]], [b[0], b[1]], [a[0], b[1]]].map(([x, y]) => [round(x), round(y)] as [number, number]);
}

/** A circle around a place, as a 48-corner ring. */
export function circleRing(c: [number, number], radiusM: number, n = 48): Ring {
  const dLat = radiusM / 111320, dLng = radiusM / (111320 * Math.cos(rad(c[1])));
  return Array.from({ length: n }, (_, i) => {
    const t = (2 * Math.PI * i) / n;
    return [round(c[0] + dLng * Math.cos(t)), round(c[1] + dLat * Math.sin(t))] as [number, number];
  });
}

/** A strip of the given width along a path (a road): left side out, right side back. */
export function stripAlong(path: Ring, widthM: number): Ring {
  if (path.length < 2) return [];
  const lat0 = rad(path[0][1]);
  const kx = 111320 * Math.cos(lat0), ky = 111320;
  const xy = path.map(([lng, lat]) => [lng * kx, lat * ky]);
  const h = widthM / 2;
  const left: [number, number][] = [], right: [number, number][] = [];
  for (let i = 0; i < xy.length; i++) {
    // The direction at a corner is the average of the two segments meeting there.
    const a = xy[Math.max(0, i - 1)], b = xy[Math.min(xy.length - 1, i + 1)];
    let dx = b[0] - a[0], dy = b[1] - a[1];
    const len = Math.hypot(dx, dy) || 1;
    dx /= len; dy /= len;
    left.push([xy[i][0] - dy * h, xy[i][1] + dx * h]);
    right.push([xy[i][0] + dy * h, xy[i][1] - dx * h]);
  }
  return [...left, ...right.reverse()].map(([x, y]) => [round(x / kx), round(y / ky)] as [number, number]);
}

/** Convex hull (Andrew's monotone chain). */
export function hull(pts: [number, number][]): Ring {
  const p = [...pts].sort((a, b) => a[0] - b[0] || a[1] - b[1]);
  if (p.length < 3) return p;
  const cross = (o: number[], a: number[], b: number[]) => (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
  const lo: [number, number][] = [], up: [number, number][] = [];
  for (const q of p) { while (lo.length >= 2 && cross(lo[lo.length - 2], lo[lo.length - 1], q) <= 0) lo.pop(); lo.push(q); }
  for (const q of [...p].reverse()) { while (up.length >= 2 && cross(up[up.length - 2], up[up.length - 1], q) <= 0) up.pop(); up.push(q); }
  return [...lo.slice(0, -1), ...up.slice(0, -1)];
}

/**
 * The outline around neighbouring polygons (picked panchayats). Panchayat borders share their corners, so the edges
 * two panchayats share cancel out and the edges left form the outer border. When the borders don't line up (or the
 * panchayats don't touch), the result falls back to the tightest convex outline around all of them.
 */
export function outline(rings: Ring[]): { ring: Ring; exact: boolean } {
  const key = (p: [number, number]) => `${p[0].toFixed(5)},${p[1].toFixed(5)}`;
  const edges = new Map<string, [string, string]>();
  const pt = new Map<string, [number, number]>();
  for (const r of rings) {
    for (let i = 0; i < r.length; i++) {
      const a = r[i], b = r[(i + 1) % r.length];
      const ka = key(a), kb = key(b);
      if (ka === kb) continue;
      pt.set(ka, a); pt.set(kb, b);
      const back = `${kb}|${ka}`, fwd = `${ka}|${kb}`;
      if (edges.has(back)) edges.delete(back);
      else if (edges.has(fwd)) edges.delete(fwd);
      else edges.set(fwd, [ka, kb]);
    }
  }
  const next = new Map<string, string[]>();
  for (const [a, b] of edges.values()) next.set(a, [...(next.get(a) ?? []), b]);
  const loops: Ring[] = [];
  const used = new Set<string>();
  for (const [a, b] of edges.values()) {
    if (used.has(`${a}|${b}`)) continue;
    const loop: string[] = [a];
    let cur = b, prev = a, ok = false;
    used.add(`${a}|${b}`);
    for (let guard = 0; guard < 200000; guard++) {
      if (cur === a) { ok = true; break; }
      loop.push(cur);
      const outs = (next.get(cur) ?? []).filter((n) => !used.has(`${cur}|${n}`));
      if (!outs.length) break;
      const n = outs[0];
      used.add(`${cur}|${n}`);
      prev = cur; cur = n;
    }
    void prev;
    if (ok && loop.length >= 3) loops.push(loop.map((k) => pt.get(k)!));
  }
  const all = rings.flat();
  if (!loops.length) return { ring: hull(all), exact: false };
  const best = loops.sort((x, y) => areaKm2(y) - areaKm2(x))[0];
  // If the biggest loop holds clearly less than the panchayats together, the borders didn't line up.
  const total = rings.reduce((s, r) => s + areaKm2(r), 0);
  if (areaKm2(best) < total * 0.9) return { ring: hull(all), exact: false };
  return { ring: best, exact: true };
}

/** Fewer corners, keeping the shape: drops corners closer than `tolM` to the line between their neighbours (Douglas–Peucker). */
export function simplify(ring: Ring, tolM = 15, max = 480): Ring {
  if (ring.length <= 4) return ring;
  const kx = 111320 * Math.cos(rad(ring[0][1])), ky = 111320;
  const run = (tol: number) => {
    const keep = new Array(ring.length).fill(false);
    keep[0] = keep[ring.length - 1] = true;
    const stack: [number, number][] = [[0, ring.length - 1]];
    while (stack.length) {
      const [s, e] = stack.pop()!;
      let best = -1, dmax = 0;
      const [ax, ay] = [ring[s][0] * kx, ring[s][1] * ky], [bx, by] = [ring[e][0] * kx, ring[e][1] * ky];
      const len = Math.hypot(bx - ax, by - ay) || 1;
      for (let i = s + 1; i < e; i++) {
        const d = Math.abs((bx - ax) * (ay - ring[i][1] * ky) - (ax - ring[i][0] * kx) * (by - ay)) / len;
        if (d > dmax) { dmax = d; best = i; }
      }
      if (best > 0 && dmax > tol) { keep[best] = true; stack.push([s, best], [best, e]); }
    }
    return ring.filter((_, i) => keep[i]);
  };
  let tol = tolM, out = run(tol);
  while (out.length > max) { tol *= 1.6; out = run(tol); }
  return out.map(([x, y]) => [round(x), round(y)] as [number, number]);
}

/** Cuts a ring with a half-plane (Sutherland–Hodgman): keeps the part where along-axis value is >= (or <=) `at`. */
function clip(ring: Ring, axis: 0 | 1, at: number, keepAbove: boolean): Ring {
  const ins = (p: [number, number]) => (keepAbove ? p[axis] >= at : p[axis] <= at);
  const out: Ring = [];
  for (let i = 0; i < ring.length; i++) {
    const a = ring[i], b = ring[(i + 1) % ring.length];
    const ia = ins(a), ib = ins(b);
    if (ia) out.push(a);
    if (ia !== ib) {
      const t = (at - a[axis]) / (b[axis] - a[axis]);
      out.push([a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t]);
    }
  }
  return out;
}

const band = (ring: Ring, axis: 0 | 1, lo: number, hi: number) => clip(clip(ring, axis, lo, true), axis, hi, false);

/**
 * Splits an area into `n` parts of equal size, as bands running east–west (cut north to south) or north–south.
 * Names: North/South (and Middle) for 2–3 bands cut north to south, West/East for 2–3 the other way, else Zone 1…n.
 */
export function splitEvenly(ring: Ring, n: number, dir: 'ns' | 'ew'): { name: string; ring: Ring }[] {
  if (ring.length < 3 || n < 1) return [];
  const axis: 0 | 1 = dir === 'ns' ? 1 : 0;
  const vals = ring.map((p) => p[axis]);
  const min = Math.min(...vals), max = Math.max(...vals);
  const total = areaKm2(ring);
  const cuts = [min];
  for (let k = 1; k < n; k++) {
    // Find where the band from `min` holds k/n of the area.
    let lo = cuts[k - 1], hi = max;
    for (let it = 0; it < 40; it++) {
      const mid = (lo + hi) / 2;
      if (areaKm2(band(ring, axis, min, mid)) < (total * k) / n) lo = mid; else hi = mid;
    }
    cuts.push((lo + hi) / 2);
  }
  cuts.push(max);
  const parts = Array.from({ length: n }, (_, k) => band(ring, axis, cuts[k], cuts[k + 1]).map(([x, y]) => [round(x), round(y)] as [number, number]));
  // North first when cutting north to south (bands were made south to north), west first the other way.
  const ordered = dir === 'ns' ? parts.reverse() : parts;
  const names = dir === 'ns' ? (n === 2 ? ['North zone', 'South zone'] : n === 3 ? ['North zone', 'Middle zone', 'South zone'] : null)
    : (n === 2 ? ['West zone', 'East zone'] : n === 3 ? ['West zone', 'Middle zone', 'East zone'] : null);
  return ordered.map((r, k) => ({ name: names?.[k] ?? `Zone ${k + 1}`, ring: r }));
}

/** The outer rings of every polygon in a GeoJSON geometry. */
function ringsOf(g: GeoJSON.Geometry | null | undefined): Ring[] {
  if (!g) return [];
  if (g.type === 'Polygon') return [g.coordinates[0] as Ring];
  if (g.type === 'MultiPolygon') return g.coordinates.map((p) => p[0] as Ring);
  if (g.type === 'GeometryCollection') return g.geometries.flatMap(ringsOf);
  return [];
}

export const panchayatRings = ringsOf;

/** Drops the closing corner GeoJSON and KML repeat at the end. */
const open = (r: Ring): Ring => (r.length > 1 && r[0][0] === r[r.length - 1][0] && r[0][1] === r[r.length - 1][1] ? r.slice(0, -1) : r);

/**
 * Reads an area from a GeoJSON or KML file (e.g. drawn in Google Earth or geojson.io): the biggest polygon in it,
 * with fewer corners if it has a lot. Returns null when the file has no polygon.
 */
export function parseAreaFile(name: string, text: string): Ring | null {
  let rings: Ring[] = [];
  if (/\.kml$/i.test(name) || text.trimStart().startsWith('<')) {
    const doc = new DOMParser().parseFromString(text, 'application/xml');
    const polys = Array.from(doc.getElementsByTagName('Polygon'));
    rings = polys.map((p) => {
      const outer = p.getElementsByTagName('outerBoundaryIs')[0] ?? p;
      const coords = outer.getElementsByTagName('coordinates')[0]?.textContent ?? '';
      return coords.trim().split(/\s+/).map((t) => t.split(',').map(Number)).filter((c) => c.length >= 2 && !Number.isNaN(c[0]) && !Number.isNaN(c[1]))
        .map((c) => [c[0], c[1]] as [number, number]);
    });
  } else {
    const j = JSON.parse(text) as GeoJSON.GeoJSON;
    const geoms: GeoJSON.Geometry[] = j.type === 'FeatureCollection' ? j.features.map((f) => f.geometry) : j.type === 'Feature' ? [j.geometry] : [j as GeoJSON.Geometry];
    rings = geoms.flatMap(ringsOf);
  }
  rings = rings.map(open).filter((r) => r.length >= 3);
  if (!rings.length) return null;
  const best = rings.sort((a, b) => areaKm2(b) - areaKm2(a))[0];
  return simplify(best, 5);
}

/** Compass words for a direction from a to b. */
export function compass(a: [number, number], b: [number, number]) {
  const y = b[1] - a[1], x = (b[0] - a[0]) * Math.cos(rad(a[1]));
  const deg = (Math.atan2(x, y) * 180) / Math.PI;
  const names = ['north', 'north-east', 'east', 'south-east', 'south', 'south-west', 'west', 'north-west'];
  return names[(Math.round(((deg + 360) % 360) / 45)) % 8];
}

/** The squares of a coverage grid as rings. */
export interface Grid { lat0: number; lng0: number; dLat: number; dLng: number; walked: [number, number][]; missed: [number, number][]; total: number; pct: number; cellM: number }
export const cellRing = (g: Pick<Grid, 'lat0' | 'lng0' | 'dLat' | 'dLng'>, [r, c]: [number, number]): Ring => {
  const lat = g.lat0 + r * g.dLat, lng = g.lng0 + c * g.dLng;
  return [[lng, lat], [lng + g.dLng, lat], [lng + g.dLng, lat + g.dLat], [lng, lat + g.dLat]];
};
