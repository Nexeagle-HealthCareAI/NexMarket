export interface KwStatus {
  google: { connected: boolean; gsc: boolean; gbp: boolean; ads: boolean; developerToken: boolean };
  runAt?: string | null; plannerAt?: string | null; plannerResult?: string | null; brand: string;
  keywords: number; grouped: number; withVolume: number; sources: Record<string, number>; places: string[];
}

export interface OppRow {
  id: string; name: string; department?: string | null; intent: string; status: string; score: number; demand: number;
  gapPct: number; valuePct: number; bestPosition?: number | null; peakMonths?: string | null; keywords: number; langs: string[];
  example?: string | null; trend?: number | null; enquiries: number; came: number; admitted: number; actions: number; liveActions: number;
  suggestKind: ActionKind; suggest: string;
}
export interface OppRes {
  topics: OppRow[];
  kpis: { demand: number; topics: number; foundPct?: number | null; came: number; admitted: number; nextPeak?: string | null; peakInMonths?: number | null };
  departments: string[]; districts: string[];
}

export type ActionKind = 'page' | 'post' | 'ad' | 'camp' | 'broadcast';
export type Stage = 'idea' | 'brief' | 'writing' | 'review' | 'live' | 'done';

export interface KwActionRow {
  id: string; topicId: string; kind: ActionKind; title: string; stage: Stage; ownerId?: string | null; ownerName?: string | null;
  dueOn?: string | null; linkCode?: string | null; url?: string | null; brief?: string | null; spend?: number | null;
  createdAt: string; updatedAt: string; liveAt?: string | null;
  enquiries?: number | null; came?: number | null; admitted?: number | null; costPerPatient?: number | null;
}

export interface Person { id: string; name: string }

export const KIND_LABEL: Record<ActionKind, string> = { page: 'Website page', post: 'Business Profile post', ad: 'Ad group', camp: 'Health camp', broadcast: 'WhatsApp broadcast' };
export const KIND_SHORT: Record<ActionKind, string> = { page: 'Page', post: 'Post', ad: 'Ad', camp: 'Camp', broadcast: 'Broadcast' };
export const STAGE_LABEL: Record<Stage, string> = { idea: 'Ideas', brief: 'Brief ready', writing: 'Writing', review: 'Doctor review', live: 'Live', done: 'Done' };
export const STAGES: Stage[] = ['idea', 'brief', 'writing', 'review', 'live', 'done'];
export const INTENT_LABEL: Record<string, string> = { visit: 'Visit now', compare: 'Compare', learn: 'Learn', brand: 'Our name' };
export const LANG_LABEL: Record<string, string> = { hi: 'Hindi', hinglish: 'Hinglish', en: 'English', bn: 'Bangla' };
export const SOURCE_LABEL: Record<string, string> = {
  gsc: 'Search Console', gbp: 'Business Profile', ads: 'Google Ads', planner: 'Keyword Planner', chats: 'WhatsApp', seed: 'Added by you', manual: 'Placed by you',
};
export const SUGGEST_BUTTON: Record<ActionKind, string> = { page: 'Create brief', post: 'Plan a post', ad: 'Plan an ad group', camp: 'Plan a camp', broadcast: 'Plan a broadcast' };

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
export const monthName = (m: number) => MONTHS[(m - 1 + 12) % 12];
export const peakText = (p?: string | null) => (p ? p.split(',').map((m) => monthName(Number(m))).join(', ') : '');
export const num = (n?: number | null) => (n == null ? '—' : n.toLocaleString('en-IN'));
export const positionText = (p?: number | null) => (p == null ? 'Not found' : p <= 10 ? `Page 1 (position ${p.toFixed(0)})` : `Page ${Math.ceil(p / 10)} (position ${p.toFixed(0)})`);

// ─── Shared by Today, Topics, Plan and Districts ─────────────────────────────────────────────────────────

export interface PlanItem { action: KwActionRow; topic?: { id: string; name: string; score: number; demand: number; department?: string | null } | null }
export interface PlanRes { stages: Stage[]; items: PlanItem[] }

export interface SeasonDept {
  department: string; searches: number; months: number[]; levels: number[]; peaks: number[]; dueSoon: boolean;
  topWords: string[]; topic: { id: string; name: string } | null;
}
export interface SeasonRes { district: string | null; districts: string[]; month: number; departments: SeasonDept[]; hasData: boolean }

/** Today in India as yyyy-mm-dd. */
export const todayYmd = () => new Date(Date.now() + 5.5 * 3600e3).toISOString().slice(0, 10);
export const thisMonth = () => Number(todayYmd().slice(5, 7));

/** Work not yet out (not live or done) whose due date has passed. */
export const isLate = (a: KwActionRow) => !!a.dueOn && a.stage !== 'live' && a.stage !== 'done' && a.dueOn < todayYmd();
export const daysLate = (a: KwActionRow) => (a.dueOn ? Math.max(0, Math.round((Date.parse(todayYmd()) - Date.parse(a.dueOn)) / 864e5)) : 0);

/** The plan's four columns, each holding one or two of the six stages. */
export const BOARD: { key: string; label: string; sub: string; stages: Stage[]; next: Stage }[] = [
  { key: 'todo', label: 'To do', sub: 'ideas and briefs', stages: ['idea', 'brief'], next: 'writing' },
  { key: 'making', label: 'Making', sub: 'writing and doctor review', stages: ['writing', 'review'], next: 'live' },
  { key: 'live', label: 'Live', sub: 'out and being measured', stages: ['live'], next: 'done' },
  { key: 'done', label: 'Done', sub: 'last 30 days', stages: ['done'], next: 'done' },
];
export const columnOf = (s: Stage) => BOARD.find((c) => c.stages.includes(s))!.key;

export const peaksOf = (p?: string | null) => (p ? p.split(',').map(Number).filter((m) => m >= 1 && m <= 12) : []);

/** Calendar months as "Apr – Jun", or "Dec – Jan" across the new year. */
export function monthsText(peaks: number[]) {
  if (peaks.length === 0) return '';
  const runs: [number, number][] = [];
  for (const m of [...new Set(peaks)].sort((a, b) => a - b)) {
    const last = runs[runs.length - 1];
    if (last && last[1] + 1 === m) last[1] = m; else runs.push([m, m]);
  }
  if (runs.length > 1 && runs[0][0] === 1 && runs[runs.length - 1][1] === 12) { runs[0][0] = runs[runs.length - 1][0]; runs.pop(); }
  return runs.map(([a, b]) => (a === b ? monthName(a) : `${monthName(a)} – ${monthName(b)}`)).join(', ');
}

export type Why = { text: string; tone: 'peak' | 'gap' | 'win' };
/** Why a topic is worth doing now, as a short tag. */
export function whyOf(r: Pick<OppRow, 'peakMonths' | 'bestPosition' | 'came' | 'liveActions'>, month = thisMonth()): Why {
  const peaks = peaksOf(r.peakMonths);
  const soon = [1, 2].map((d) => ((month - 1 + d) % 12) + 1).find((m) => peaks.includes(m));
  if (soon && !peaks.includes(month)) return { text: `Season starts in ${monthName(soon)}`, tone: 'peak' };
  if (r.bestPosition == null) return { text: 'Not on Google', tone: 'gap' };
  if (r.bestPosition > 10) return { text: 'Page two', tone: 'gap' };
  if (r.liveActions > 0 && r.came > 0) return { text: 'Working', tone: 'win' };
  return { text: 'Page one', tone: 'win' };
}

export type Stand = 'none' | 'two' | 'one';
export const standOf = (p?: number | null): Stand => (p == null ? 'none' : p > 10 ? 'two' : 'one');
export const STAND_LABEL: Record<Stand, string> = { none: 'Not on Google', two: 'Page two', one: 'Page one' };
