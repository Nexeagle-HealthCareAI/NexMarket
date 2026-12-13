/**
 * The pictures for a Google post, drawn in the browser from the post's own words: a 1200 × 900 info card for the post,
 * and an 8-second upright animation (1080 × 1920) for the profile's videos, Reels and Shorts. Diagrams only, no
 * photographs of people: the NMC guidelines bar a doctor's photo in promotion. The browser shapes Hindi text itself,
 * so Devanagari comes out right on any machine with a Hindi font.
 */

export interface PostArt {
  title: string;
  points: string[];
  lang: string;
  style: string;
  doctorName: string;
  doctorTitle: string;
}

const FONT = "'Noto Sans Devanagari', 'Nirmala UI', 'Kohinoor Devanagari', 'Mangal', Inter, system-ui, sans-serif";

interface Palette { bg: string; ink: string; sub: string; accent: string; onAccent: string; pill: string; pillInk: string; band: string; bandInk: string }
const PALETTES: Record<string, Palette> = {
  light: { bg: '#eaf1fb', ink: '#12285e', sub: '#24365f', accent: '#2f5fcf', onAccent: '#ffffff', pill: '#ffffff', pillInk: '#2f5fcf', band: '#2f5fcf', bandInk: '#ffffff' },
  blue: { bg: '#12285e', ink: '#ffffff', sub: '#d7def0', accent: '#ffd9a0', onAccent: '#3a2400', pill: 'rgba(255,255,255,0.14)', pillInk: '#ffffff', band: '#0b1c45', bandInk: '#ffffff' },
};
const pal = (s: string) => PALETTES[s] ?? PALETTES.light;

const label = (lang: string) => (lang === 'hi' ? 'स्वास्थ्य जानकारी' : lang === 'en' ? 'Health tip' : 'Health jaankari');

let fontsReady: Promise<void> | null = null;
/** Loads Noto Sans Devanagari once (falls back to the system's Hindi font if it can't). */
export function ensureFonts(): Promise<void> {
  if (fontsReady) return fontsReady;
  fontsReady = (async () => {
    try {
      if (!document.querySelector('link[data-gpost-fonts]')) {
        const l = document.createElement('link');
        l.rel = 'stylesheet';
        l.href = 'https://fonts.googleapis.com/css2?family=Noto+Sans+Devanagari:wght@400;600;700;800&display=swap';
        l.setAttribute('data-gpost-fonts', '1');
        document.head.appendChild(l);
      }
      const loads = ['400', '600', '700', '800'].map((w) => document.fonts.load(`${w} 40px 'Noto Sans Devanagari'`, 'पथरी'));
      await Promise.race([Promise.all(loads), new Promise((r) => setTimeout(r, 3000))]);
    } catch { /* the system font is used instead */ }
  })();
  return fontsReady;
}

function wrap(ctx: CanvasRenderingContext2D, text: string, width: number): string[] {
  const words = text.trim().split(/\s+/).filter(Boolean);
  const lines: string[] = [];
  let line = '';
  for (const w of words) {
    const next = line ? `${line} ${w}` : w;
    if (line && ctx.measureText(next).width > width) { lines.push(line); line = w; } else line = next;
  }
  if (line) lines.push(line);
  return lines;
}

function roundRect(ctx: CanvasRenderingContext2D, x: number, y: number, w: number, h: number, r: number) {
  ctx.beginPath();
  ctx.moveTo(x + r, y);
  ctx.arcTo(x + w, y, x + w, y + h, r);
  ctx.arcTo(x + w, y + h, x, y + h, r);
  ctx.arcTo(x, y + h, x, y, r);
  ctx.arcTo(x, y, x + w, y, r);
  ctx.closePath();
}

/** Kidney, its tube and the bladder, drawn in a 360 × 520 box at (x, y) and scaled by s. */
function drawUrinary(ctx: CanvasRenderingContext2D, x: number, y: number, s: number, stone = 1) {
  ctx.save();
  ctx.translate(x, y);
  ctx.scale(s, s);
  ctx.lineWidth = 6;
  ctx.strokeStyle = '#c06b58';
  ctx.fillStyle = '#f2b8a8';
  const kidney = new Path2D('M150 40C80 40 40 100 40 170C40 240 80 300 150 300C185 300 200 280 200 255C200 235 180 225 180 205C180 185 200 175 200 155C200 100 190 40 150 40Z');
  ctx.fill(kidney); ctx.stroke(kidney);
  ctx.lineWidth = 10; ctx.lineCap = 'round';
  ctx.stroke(new Path2D('M175 200c40 40 50 110 50 190'));
  ctx.lineWidth = 6; ctx.fillStyle = '#f6d3c8';
  ctx.beginPath(); ctx.ellipse(225, 440, 85, 60, 0, 0, Math.PI * 2); ctx.fill(); ctx.stroke();
  if (stone > 0) {
    ctx.fillStyle = '#8a6d4a'; ctx.strokeStyle = '#5e4a31'; ctx.lineWidth = 4;
    ctx.beginPath(); ctx.arc(205, 280, 14 * stone, 0, Math.PI * 2); ctx.fill(); ctx.stroke();
  }
  ctx.restore();
}

function drop(ctx: CanvasRenderingContext2D, x: number, y: number, r: number, alpha = 1) {
  ctx.save();
  ctx.globalAlpha = alpha;
  ctx.fillStyle = '#5aa9e6';
  ctx.beginPath();
  ctx.moveTo(x, y - r * 2);
  ctx.bezierCurveTo(x + r * 0.2, y - r * 1.2, x + r, y - r * 0.6, x + r, y);
  ctx.arc(x, y, r, 0, Math.PI);
  ctx.bezierCurveTo(x - r, y - r * 0.6, x - r * 0.2, y - r * 1.2, x, y - r * 2);
  ctx.fill();
  ctx.restore();
}

function band(ctx: CanvasRenderingContext2D, p: Palette, a: PostArt, w: number, h: number, y: number, size: number) {
  ctx.fillStyle = p.band;
  ctx.fillRect(0, y, w, h);
  ctx.fillStyle = p.bandInk;
  ctx.textBaseline = 'middle';
  ctx.font = `700 ${size}px ${FONT}`;
  ctx.textAlign = 'left';
  ctx.fillText(a.doctorName, 72, y + h / 2);
  ctx.font = `500 ${Math.round(size * 0.82)}px ${FONT}`;
  ctx.textAlign = 'right';
  ctx.fillText(a.doctorTitle, w - 72, y + h / 2);
  ctx.textAlign = 'left';
}

/** The 1200 × 900 card that goes on the post. */
export function drawCard(canvas: HTMLCanvasElement, a: PostArt) {
  const W = 1200, H = 900;
  canvas.width = W; canvas.height = H;
  const ctx = canvas.getContext('2d')!;
  const p = pal(a.style);
  ctx.fillStyle = p.bg;
  ctx.fillRect(0, 0, W, H);

  const left = 72, colW = 640;
  let y = 64;
  // Label
  ctx.font = `600 24px ${FONT}`;
  const lw = ctx.measureText(label(a.lang)).width + 36;
  ctx.fillStyle = p.pill; roundRect(ctx, left, y, lw, 46, 23); ctx.fill();
  ctx.fillStyle = p.pillInk; ctx.textBaseline = 'middle'; ctx.fillText(label(a.lang), left + 18, y + 24);
  y += 46 + 30;

  // Headline: 64 px, smaller when it runs past three lines
  let size = 64, lines: string[] = [];
  for (; size >= 44; size -= 4) {
    ctx.font = `800 ${size}px ${FONT}`;
    lines = wrap(ctx, a.title, colW);
    if (lines.length <= 3) break;
  }
  ctx.fillStyle = p.ink; ctx.textBaseline = 'top';
  for (const l of lines.slice(0, 4)) { ctx.fillText(l, left, y); y += size * 1.25; }
  y += 22;

  // Points
  ctx.font = `500 30px ${FONT}`;
  a.points.slice(0, 3).forEach((pt, i) => {
    const pl = wrap(ctx, pt, colW - 60).slice(0, 2);
    ctx.fillStyle = p.accent; ctx.beginPath(); ctx.arc(left + 20, y + 22, 20, 0, Math.PI * 2); ctx.fill();
    ctx.fillStyle = p.onAccent; ctx.font = `700 22px ${FONT}`; ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
    ctx.fillText(String(i + 1), left + 20, y + 23);
    ctx.textAlign = 'left'; ctx.textBaseline = 'top'; ctx.fillStyle = p.sub; ctx.font = `500 30px ${FONT}`;
    pl.forEach((l, j) => ctx.fillText(l, left + 60, y + 4 + j * 42));
    y += Math.max(1, pl.length) * 42 + 18;
  });

  // Diagram on the right
  drawUrinary(ctx, 800, 150, 0.95);
  drop(ctx, 1110, 170, 22);
  drop(ctx, 1140, 270, 14, 0.8);

  band(ctx, p, a, W, 92, H - 92, 28);
}

/** The card as a PNG file. */
export function cardBlob(a: PostArt): Promise<Blob> {
  const c = document.createElement('canvas');
  drawCard(c, a);
  return new Promise((resolve, reject) => c.toBlob((b) => (b ? resolve(b) : reject(new Error('The card could not be made.'))), 'image/png'));
}

const ease = (t: number) => (t <= 0 ? 0 : t >= 1 ? 1 : 1 - Math.pow(1 - t, 3));
const seg = (t: number, a: number, b: number) => ease((t - a) / (b - a));

/** One frame of the 8-second animation at time t (seconds). */
export function drawFrame(ctx: CanvasRenderingContext2D, t: number, a: PostArt) {
  const W = 1080, H = 1920;
  const p = pal(a.style);
  ctx.fillStyle = p.bg;
  ctx.fillRect(0, 0, W, H);
  ctx.textBaseline = 'top';
  ctx.textAlign = 'left';

  // Label and headline slide in, then stay
  const s0 = seg(t, 0, 0.8);
  ctx.globalAlpha = s0;
  ctx.font = `600 40px ${FONT}`;
  const lw = ctx.measureText(label(a.lang)).width + 56;
  ctx.fillStyle = p.pill; roundRect(ctx, 80, 150 - (1 - s0) * 40, lw, 72, 36); ctx.fill();
  ctx.fillStyle = p.pillInk; ctx.textBaseline = 'middle'; ctx.fillText(label(a.lang), 108, 187 - (1 - s0) * 40);
  ctx.textBaseline = 'top';
  let size = 88, lines: string[] = [];
  for (; size >= 60; size -= 6) { ctx.font = `800 ${size}px ${FONT}`; lines = wrap(ctx, a.title, W - 160); if (lines.length <= 3) break; }
  ctx.fillStyle = p.ink;
  let y = 270 + (1 - s0) * 60;
  for (const l of lines.slice(0, 4)) { ctx.fillText(l, 80, y); y += size * 1.22; }
  ctx.globalAlpha = 1;

  // Diagram: grows in, a stone forms from small grains between 4 and 6 seconds
  const dg = seg(t, 0.4, 1.6);
  const top = 590, sc = 1.45, dx = 250;
  ctx.globalAlpha = dg;
  const grains = seg(t, 4, 5.6);
  drawUrinary(ctx, dx, top + (1 - dg) * 80, sc, t < 4 ? 0 : grains);
  if (t >= 3.6 && t < 5.6) {
    ctx.fillStyle = '#8a6d4a';
    for (let i = 0; i < 6; i++) {
      const ang = (i / 6) * Math.PI * 2;
      const r = 120 * (1 - grains);
      ctx.beginPath(); ctx.arc(dx + 205 * sc + Math.cos(ang) * r, top + 280 * sc + Math.sin(ang) * r, 8, 0, Math.PI * 2); ctx.fill();
    }
  }
  // Water drops fall in the first half, thin out after
  for (let i = 0; i < 3; i++) {
    const ph = ((t * 0.7 + i / 3) % 1);
    const alpha = t < 3 ? 1 - ph * 0.6 : Math.max(0, 0.9 - (t - 3)) * (1 - ph);
    drop(ctx, 880 - i * 70, top - 20 + ph * 300, 24, alpha * dg);
  }
  ctx.globalAlpha = 1;

  // The three points, one every two seconds, in a box at the bottom
  const boxY = 1460;
  const shown = a.points.slice(0, 3);
  const idx = t < 2 ? -1 : Math.min(shown.length - 1, Math.floor((t - 2) / 2));
  if (idx >= 0) {
    const pt = shown[idx];
    const s = seg(t, 2 + idx * 2, 2.5 + idx * 2);
    ctx.globalAlpha = s;
    ctx.fillStyle = p.accent;
    roundRect(ctx, 80, boxY + (1 - s) * 40, W - 160, 230, 36); ctx.fill();
    ctx.fillStyle = p.onAccent; ctx.font = `700 58px ${FONT}`;
    const pl = wrap(ctx, pt, W - 260).slice(0, 2);
    const block = pl.length * 72;
    pl.forEach((l, j) => ctx.fillText(l, 130, boxY + (1 - s) * 40 + 127 - block / 2 + j * 72));
    ctx.globalAlpha = 1;
  }
  // Dots for progress
  shown.forEach((_, i) => {
    ctx.fillStyle = i <= idx ? p.accent : 'rgba(127,127,127,0.35)';
    ctx.beginPath(); ctx.arc(W / 2 - 40 + i * 40, 1730, 10, 0, Math.PI * 2); ctx.fill();
  });

  band(ctx, p, a, W, 120, H - 120, 40);
}

/** Which video format this browser can record: MP4 where it can (Google takes MP4), else WebM. */
export function recordType(): string | null {
  if (typeof MediaRecorder === 'undefined') return null;
  return ['video/mp4;codecs=avc1.42E01E', 'video/mp4;codecs=avc1', 'video/mp4', 'video/webm;codecs=vp9', 'video/webm'].find((t) => MediaRecorder.isTypeSupported(t)) ?? null;
}

/** Records the 8-second animation in real time. Keep the tab open while it runs. */
export async function recordAnimation(a: PostArt, onProgress?: (f: number) => void): Promise<Blob | null> {
  const type = recordType();
  if (!type) return null;
  const c = document.createElement('canvas');
  c.width = 1080; c.height = 1920;
  const ctx = c.getContext('2d')!;
  drawFrame(ctx, 0, a);
  const stream = c.captureStream(30);
  const rec = new MediaRecorder(stream, { mimeType: type, videoBitsPerSecond: 4_000_000 });
  const chunks: Blob[] = [];
  rec.ondataavailable = (e) => { if (e.data.size) chunks.push(e.data); };
  const stopped = new Promise<void>((r) => { rec.onstop = () => r(); });
  rec.start(250);
  const start = performance.now();
  await new Promise<void>((resolve) => {
    const tick = () => {
      const t = (performance.now() - start) / 1000;
      drawFrame(ctx, Math.min(t, 8), a);
      onProgress?.(Math.min(1, t / 8));
      if (t >= 8.3) resolve(); else requestAnimationFrame(tick);
    };
    requestAnimationFrame(tick);
  });
  rec.stop();
  await stopped;
  stream.getTracks().forEach((tr) => tr.stop());
  return new Blob(chunks, { type: type.split(';')[0] });
}
