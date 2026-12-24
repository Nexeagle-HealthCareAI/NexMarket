import { readFile } from 'node:fs/promises';
import path from 'node:path';

/**
 * Public health game people open from a QR poster (no sign-in): /g/sehat.
 * The page itself is public/games/sehat.html; here the CRM API's address is put in, so the game can count
 * opens, plays, finishes and WhatsApp taps (per day, no personal data) in Website → Games.
 */
const API = process.env.NEXT_PUBLIC_API_URL ?? 'http://localhost:5000';

export const dynamic = 'force-dynamic';

export async function GET() {
  const file = path.join(process.cwd(), 'public', 'games', 'sehat.html');
  const html = (await readFile(file, 'utf8')).replace("'__NX_API__'", JSON.stringify(API.replace(/\/+$/, '')));
  return new Response(html, {
    headers: {
      'Content-Type': 'text/html; charset=utf-8',
      'Cache-Control': 'public, max-age=300',
      'X-Robots-Tag': 'noindex',
    },
  });
}
