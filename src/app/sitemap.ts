import type { MetadataRoute } from 'next';
import { headers } from 'next/headers';

export default async function sitemap(): Promise<MetadataRoute.Sitemap> {
  const h = await headers();
  const host = h.get('x-forwarded-host') ?? h.get('host');
  if (!host) return [];
  const base = `${h.get('x-forwarded-proto') ?? 'https'}://${host}`;
  return [
    { url: `${base}/login`, changeFrequency: 'monthly', priority: 1 },
    { url: `${base}/signup`, changeFrequency: 'monthly', priority: 0.8 },
  ];
}
