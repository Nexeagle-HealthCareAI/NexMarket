export type Tone = 'neutral' | 'accent' | 'ok' | 'warn' | 'bad' | 'info';

export interface ScorePart { key: string; label: string; score: number; max: number; measured: boolean; note: string }
export interface Todo { key: string; area: string; title: string; why: string; who: string; priority: number; path?: string | null; itemId?: string | null; card?: string | null }
export interface Alert { kind: string; text: string; tone: Tone }
export interface TrendWeek { week: string; searchClicks: number; searchShown: number; calls: number; directions: number; organicVisits?: number | null }
export interface TodayData {
  site?: string | null; score: number; parts: ScorePart[]; todos: Todo[]; alerts: Alert[]; trend: TrendWeek[];
  crawledAt?: string | null; indexedAt?: string | null; counts: Record<string, number>;
}

export interface RankWeek { week: string; impressions: number; clicks: number; position?: number | null }
export interface RankTarget { label: string; match: string; town: string; weeks: RankWeek[]; topSearches: string[] }
export interface RanksData { towns: string[]; targets: RankTarget[] }

export interface SeoPageRow {
  path: string; status: number; redirectTo?: string | null; title?: string | null; description?: string | null; h1: number; canonical?: string | null;
  noIndex: boolean; lang?: string | null; schema: string[]; images: number; imagesNoAlt: number; words: number; linksOut: number; linksIn: number;
  brokenLinks: string[]; towns: string[]; inSitemap: boolean; hidden: boolean; issues: string[];
  index?: string | null; indexReason?: string | null; clicks: number; impressions: number; position: number;
  itemId?: string | null; itemTitle?: string | null; type?: string | null;
}
export interface PagesData {
  crawledAt?: string | null; site?: string | null; error?: string | null; robotsOk: boolean; robotsNote?: string | null;
  sitemapCount: number; sitemapBroken: string[]; searchError?: string | null; pages: SeoPageRow[];
}

export const when = (d?: string | null) => (d ? new Date(d).toLocaleString('en-IN', { day: 'numeric', month: 'short', hour: 'numeric', minute: '2-digit' }) : '');
export const weekText = (d: string) => new Date(`${d}T00:00:00`).toLocaleDateString('en-IN', { day: 'numeric', month: 'short' });

/** Average place over the last n weeks, weighted by how often the search was shown. */
export function avgPlace(weeks: RankWeek[], n: number, skip = 0): number | null {
  const ws = weeks.slice(0, weeks.length - skip).slice(-n).filter((w) => w.position != null && w.impressions > 0);
  const impr = ws.reduce((s, w) => s + w.impressions, 0);
  return impr > 0 ? ws.reduce((s, w) => s + (w.position ?? 0) * w.impressions, 0) / impr : null;
}
