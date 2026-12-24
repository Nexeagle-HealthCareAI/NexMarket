import { readFile } from 'node:fs/promises';
import path from 'node:path';

/**
 * Public QR health games (no sign-in): /g/<link>, for example /g/sehat. A ?p=<place> on the link says which
 * poster or banner the QR code was on. The page is public/games/penalty.html; it loads the approved game from
 * the CRM API and records each play (answers, score, place, an optional village; nothing personal).
 */
const API = (process.env.NEXT_PUBLIC_API_URL ?? 'http://localhost:5000').replace(/\/+$/, '');

export const dynamic = 'force-dynamic';

export async function GET(_req: Request, { params }: { params: Promise<{ slug: string }> }) {
  const { slug } = await params;
  const clean = (slug ?? '').toLowerCase().replace(/[^a-z0-9-]/g, '').slice(0, 40);
  if (!clean) return new Response('Not found', { status: 404 });
  const file = path.join(process.cwd(), 'public', 'games', 'penalty.html');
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
