import { readFile } from 'node:fs/promises';
import path from 'node:path';

/**
 * Public QR health games (no sign-in): /g/<link>, for example /g/sehat. A ?p=<place> on the link says which
 * poster or banner the QR code was on. The page is public/games/penalty.html; it loads the approved game from
 * the CRM API and records each play (answers, score, place, an optional village; nothing personal).
 * The game's style picks the page: "newyear" → public/games/newyear.html, anything else → penalty.html.
 */
const PAGES: Record<string, string> = { newyear: 'newyear.html', penalty: 'penalty.html' };

async function templateOf(slug: string): Promise<string> {
  try {
    const res = await fetch(`${API}/api/v1/public/games/${slug}`, { next: { revalidate: 60 }, signal: AbortSignal.timeout(3000) });
    if (!res.ok) return 'penalty';
    const g = (await res.json()) as { template?: string };
    return g.template && PAGES[g.template] ? g.template : 'penalty';
  } catch {
    return 'penalty';
  }
}
const API = (process.env.NEXT_PUBLIC_API_URL ?? 'http://localhost:5000').replace(/\/+$/, '');

export const dynamic = 'force-dynamic';

export async function GET(_req: Request, { params }: { params: Promise<{ slug: string }> }) {
  const { slug } = await params;
  const clean = (slug ?? '').toLowerCase().replace(/[^a-z0-9-]/g, '').slice(0, 40);
  if (!clean) return new Response('Not found', { status: 404 });
  const file = path.join(process.cwd(), 'public', 'games', PAGES[await templateOf(clean)]);
  const html = (await readFile(file, 'utf8'))
    .replace("'__NX_API__'", JSON.stringify(API))
    .replace("'__NX_SLUG__'", JSON.stringify(clean));
  return new Response(html, {
    headers: {
      'Content-Type': 'text/html; charset=utf-8',
      'Cache-Control': 'public, max-age=300',
      'X-Robots-Tag': 'noindex',
    },
  });
}
