export interface FunnelRow { source: string; label: string; leads: number; replied: number; booked: number; arrived: number; admitted: number }
export interface Period {
  from: string; to: string; leads: number; replied: number; booked: number; arrived: number; admitted: number;
  medianReplyMinutes: number | null; repliedIn15Share: number | null; visitsDue: number; visitsCame: number; bySource: FunnelRow[];
}
export interface Leak { area: string; text: string; count: number; weight: number }
export interface Scorecard {
  now: Period; before: Period;
  callbacks: { open: number; late: number; doneInPeriod: number; medianHoursLate: number | null; lateByOwner: { who: string; late: number }[] };
  spend: { googleAds: number | null; meta: number | null; adPatients: number; costPerAdPatient: number | null; note: string | null };
  chatsUnanswered: number;
  leaks: Leak[];
  note: string;
}
export interface DayStat {
  day: string; leads: number; replied: number; booked: number; arrived: number; admitted: number; medianReplyMinutes: number | null;
  lateCallbacks: number | null; chatsWaiting: number | null; googleAds: number | null; meta: number | null; adLeads: number; adArrived: number;
}
export interface Version { n: number; text: string; why: string; status: string; by: string; via: string; at: string; decidedBy?: string | null; decidedAt?: string | null }
export interface BookRow {
  key: string; title: string; area: string; drifted: boolean;
  active: { n: number; at: string; decidedBy?: string | null; decidedAt?: string | null } | null;
  proposed: { n: number; why: string; by: string; via: string; at: string } | null; versions: number;
}
export interface Book { key: string; title: string; area: string; active: Version | null; proposed: Version | null; versions: Version[]; drifted: boolean }
export interface Entry {
  id: string; at: string; area: string; kind: string; title: string; detail?: string | null; source?: string | null;
  metric?: string | null; before?: string | null; after?: string | null; checkOn?: string | null; status: string; result?: string | null; by: string; via: string;
}

export const DESK_KEY = 'whatsapp-replies';

export const day = (s: string) => new Date(s.length === 10 ? `${s}T00:00:00+05:30` : s).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', timeZone: 'Asia/Kolkata' });
export const pct = (a: number, b: number) => (b > 0 ? Math.round((100 * a) / b) : null);
export const rupees = (n: number | null | undefined) => (n == null ? '–' : `₹${Math.round(n).toLocaleString('en-IN')}`);

/** Where to act on a leak. */
export const LEAK_LINK: Record<string, { href: string; label: string }> = {
  callbacks: { href: '/admin/whatsapp?tab=callbacks', label: 'Open call backs' },
  whatsapp: { href: '/admin/whatsapp', label: 'Open WhatsApp' },
  visits: { href: '/admin/leads', label: 'Open leads' },
  leads: { href: '/admin/lead-sources', label: 'Open lead sources' },
  ads: { href: '/admin/google', label: 'Open ads' },
};
export const AREA_LABEL: Record<string, string> = {
  callbacks: 'Call backs', whatsapp: 'WhatsApp', visits: 'Visits', leads: 'Leads', ads: 'Ads', seo: 'SEO', reviews: 'Reviews', content: 'Content', system: 'System',
};

/** Line diff (longest common subsequence) between the text in use and a proposal. */
export function diffLines(a: string, b: string): { kind: 'same' | 'add' | 'del'; text: string }[] {
  const x = a.split('\n'), y = b.split('\n');
  const n = x.length, m = y.length;
  if (n * m > 400_000) return [...x.map((t) => ({ kind: 'del' as const, text: t })), ...y.map((t) => ({ kind: 'add' as const, text: t }))];
  const L: number[][] = Array.from({ length: n + 1 }, () => new Array<number>(m + 1).fill(0));
  for (let i = n - 1; i >= 0; i--) for (let j = m - 1; j >= 0; j--) L[i][j] = x[i] === y[j] ? L[i + 1][j + 1] + 1 : Math.max(L[i + 1][j], L[i][j + 1]);
  const out: { kind: 'same' | 'add' | 'del'; text: string }[] = [];
  let i = 0, j = 0;
  while (i < n && j < m) {
    if (x[i] === y[j]) { out.push({ kind: 'same', text: x[i] }); i++; j++; }
    else if (L[i + 1][j] >= L[i][j + 1]) out.push({ kind: 'del', text: x[i++] });
    else out.push({ kind: 'add', text: y[j++] });
  }
  while (i < n) out.push({ kind: 'del', text: x[i++] });
  while (j < m) out.push({ kind: 'add', text: y[j++] });
  return out;
}
