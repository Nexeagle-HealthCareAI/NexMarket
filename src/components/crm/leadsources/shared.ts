/** Types and helpers shared by the Lead sources tabs. */

export interface Row { key: string; label: string; leads: number; contacted: number; appointment: number; came: number; admitted: number; lost: number; cost?: number | null }
export interface Report {
  days: number; total: Row; unknown: number; unknownShare: number;
  bySource: Row[]; byLink: Row[]; campaigns: Row[]; byPartner: Row[];
  weeks: { week: string; total: number; came: number }[];
  googleAds?: { spend: number; currency: string; leads: number; came: number; admitted: number; perLead?: number | null; perPatient?: number | null; sendsToAds: boolean } | null;
}
export interface LinkItem {
  id: string; code: string; name: string; channel: string; hoardingId?: string | null; hoarding?: string | null; cost?: number | null; note?: string | null;
  isActive: boolean; createdAt: string; leads: number; came: number;
  kind: string; topicId?: string | null; topic?: string | null; ownerId?: string | null; publishedOn?: string | null;
  mediaId?: string | null; adId?: string | null; broadcastId?: string | null; pagePath?: string | null;
  links: { whatsapp: string | null; message: string; website: string | null; instagram?: string | null; messenger?: string | null; caption: string };
}
export interface LinksRes { connected: boolean; siteUrl?: string | null; channels: { code: string; label: string }[]; items: LinkItem[] }
export interface Hoarding { id: string; place: string; block?: string | null; rent?: number | null; status: string }

export type Tab = 'overview' | 'links' | 'setup';

export const KINDS: { key: string; label: string }[] = [
  { key: 'reel', label: 'Reel' }, { key: 'post', label: 'Post' }, { key: 'story', label: 'Story' }, { key: 'video', label: 'Video' },
  { key: 'ad', label: 'Ad' }, { key: 'template', label: 'WhatsApp template / broadcast' }, { key: 'page', label: 'Website page or blog' },
  { key: 'poster', label: 'Poster or pamphlet' }, { key: 'place', label: 'A place (bio, hoarding, newspaper…)' },
];
export const KIND_SHORT: Record<string, string> = { reel: 'Reel', post: 'Post', story: 'Story', video: 'Video', ad: 'Ad', template: 'Template', page: 'Page', poster: 'Poster', place: 'Place' };
export const SOCIAL_KINDS = ['reel', 'post', 'story', 'video'];
export const PRINT_CHANNELS = ['hoarding', 'print', 'pamphlet', 'poster', 'radio'];

/** The channel groups the work list filters by. */
export const GROUPS: { key: string; label: string; test: (l: LinkItem) => boolean }[] = [
  { key: 'all', label: 'All', test: () => true },
  { key: 'instagram', label: 'Instagram', test: (l) => l.channel === 'instagram' && l.kind !== 'template' },
  { key: 'facebook', label: 'Facebook', test: (l) => l.channel === 'facebook' && l.kind !== 'template' },
  { key: 'google', label: 'Google', test: (l) => l.channel === 'google' || l.channel === 'youtube' },
  { key: 'whatsapp', label: 'WhatsApp', test: (l) => l.kind === 'template' },
  { key: 'website', label: 'Website', test: (l) => l.kind === 'page' || l.channel === 'website' },
  { key: 'print', label: 'Print and places', test: (l) => l.kind === 'poster' || PRINT_CHANNELS.includes(l.channel) },
];

/** A short initial and colour for the item's channel, so the list can be scanned by eye. */
export function badgeOf(l: LinkItem): { text: string; tone: string } {
  if (l.kind === 'template') return { text: 'WA', tone: 'wa' };
  switch (l.channel) {
    case 'instagram': return { text: 'IG', tone: 'ig' };
    case 'facebook': return { text: 'FB', tone: 'fb' };
    case 'google': return { text: 'G', tone: 'gg' };
    case 'youtube': return { text: 'YT', tone: 'yt' };
    case 'website': return { text: 'WEB', tone: 'web' };
    default: return { text: (l.channel[0] ?? '?').toUpperCase(), tone: 'print' };
  }
}

/** Where the item stands: paused, new, no leads yet, bringing leads or bringing patients. */
export function statusOf(l: LinkItem): { label: string; tone: 'muted' | 'new' | 'quiet' | 'good' | 'ok' } {
  if (!l.isActive) return { label: 'Paused', tone: 'muted' };
  if (l.came > 0) return { label: 'Bringing patients', tone: 'good' };
  if (l.leads > 0) return { label: 'Bringing leads', tone: 'ok' };
  const ageDays = (Date.now() - new Date(l.createdAt).getTime()) / 86400000;
  return ageDays < 14 ? { label: 'Not used yet', tone: 'new' } : { label: 'No leads yet', tone: 'quiet' };
}

export interface Use { key: string; label: string; hint: string; value?: string | null; qr?: boolean }

/** The ways to use an item's links, each with a line on where it goes. */
export function usesOf(l: LinkItem): Use[] {
  const social = SOCIAL_KINDS.includes(l.kind);
  const waHint = l.kind === 'place' && l.channel === 'instagram' ? 'Instagram → Edit profile → Links → Add external link'
    : l.kind === 'place' && l.channel === 'facebook' ? 'Facebook page → Edit action button → WhatsApp'
    : l.channel === 'google' ? 'Business Profile → Contact, or the ad’s final link'
    : l.kind === 'page' || l.channel === 'website' ? 'Your website’s WhatsApp button'
    : social ? 'Story link sticker, bio or pinned comment'
    : l.kind === 'ad' ? 'The ad’s WhatsApp destination'
    : 'Anywhere people can tap it';
  const out: Use[] = [];
  if (l.links.whatsapp) out.push({ key: 'wa', label: 'WhatsApp link', hint: waHint, value: l.links.whatsapp });
  if (social) out.push({ key: 'caption', label: 'Caption line', hint: 'End the caption with it: Hindi and English, with the code', value: l.links.caption });
  if (l.links.instagram) out.push({ key: 'ig', label: 'Instagram DM link', hint: 'Opens an Instagram chat that tells NexMarket the code', value: l.links.instagram });
  if (l.links.messenger) out.push({ key: 'ms', label: 'Messenger link', hint: 'For Facebook posts and comments', value: l.links.messenger });
  if (l.links.website) out.push({ key: 'web', label: 'Website link', hint: 'For posts that send people to your website', value: l.links.website });
  if (l.links.whatsapp) out.push({ key: 'qr', label: 'QR poster', hint: 'For print: scanning opens WhatsApp with the code typed', qr: true });
  return out;
}

export const pct = (a: number, b: number) => (b ? Math.round((100 * a) / b) : 0);
