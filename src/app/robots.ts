import type { MetadataRoute } from 'next';
import { headers } from 'next/headers';

// Search engines may read the sign-in and sign-up pages, and nothing behind a sign-in or on a patient's QR page.
export default async function robots(): Promise<MetadataRoute.Robots> {
  const h = await headers();
  const host = h.get('x-forwarded-host') ?? h.get('host');
  const proto = h.get('x-forwarded-proto') ?? 'https';
  return {
    rules: [{ userAgent: '*', allow: ['/login', '/signup'], disallow: ['/admin', '/home', '/api', '/connect', '/change-password', '/forgot', '/c/', '/g/'] }],
    ...(host ? { sitemap: `${proto}://${host}/sitemap.xml` } : {}),
  };
}
