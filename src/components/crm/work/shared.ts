/** Types and helpers for the team board. */

export type Status = 'idea' | 'todo' | 'doing' | 'review' | 'done';
export type Priority = 'urgent' | 'high' | 'normal' | 'low';
export type Repeat = 'none' | 'daily' | 'weekdays' | 'weekly' | 'monthly';
export interface CheckItem { id: string; text: string; done: boolean }
export interface Card {
  id: string; number: number; title: string; description?: string | null; status: Status; order: number; priority: Priority;
  dueDate?: string | null; assignees: string[]; labels: string[]; project?: string | null; checklist: CheckItem[]; checkDone: number; checkTotal: number;
  link?: string | null; repeat: Repeat; comments: number; archived: boolean; createdBy: string; createdAt: string; updatedAt: string;
  startedAt?: string | null; doneAt?: string | null; doneBy?: string | null; overdue: boolean;
  /** Sub-tasks: the parent card (for a sub-task), and how many sub-tasks a card has and how many are done. */
  parentId?: string | null; parent?: { id: string; number: number; title: string; type?: IssueType } | null; subTotal: number; subDone: number;
  /** Issue tracking (like Jira). Older replies may leave these out. */
  type?: IssueType; startDate?: string | null; storyPoints?: number | null; estimateMinutes?: number | null; spentMinutes?: number;
  sprintId?: string | null; rank?: number; reporter?: string; severity?: Severity | null; resolution?: string | null;
  environment?: string | null; steps?: string | null; expected?: string | null; actual?: string | null; acceptance?: string | null; watchers?: string[];
}
export type IssueType = 'epic' | 'feature' | 'story' | 'task' | 'bug' | 'subtask';
export type Severity = 'blocker' | 'critical' | 'major' | 'minor' | 'trivial';
export const ISSUE_TYPES: IssueType[] = ['epic', 'feature', 'story', 'task', 'bug', 'subtask'];
export const TYPE_META: Record<IssueType, { label: string; color: string; hint: string }> = {
  epic: { label: 'Epic', color: '#7b3fe4', hint: 'A big goal that takes weeks: holds features, stories, tasks and bugs.' },
  feature: { label: 'Feature', color: '#0e7490', hint: 'Something new for patients or the team, made of stories and tasks.' },
  story: { label: 'Story', color: '#0f8a5f', hint: 'What someone needs, written from their side: “As a patient I want…”.' },
  task: { label: 'Task', color: '#0a72d6', hint: 'A piece of work to do.' },
  bug: { label: 'Bug', color: '#c0271e', hint: 'Something that is wrong and needs fixing.' },
  subtask: { label: 'Sub-task', color: '#5a6478', hint: 'A smaller step of a story, task or bug.' },
};
export const SEVERITY: Record<Severity, { label: string; color: string }> = {
  blocker: { label: 'Blocker', color: '#7a0f0a' }, critical: { label: 'Critical', color: '#b42318' }, major: { label: 'Major', color: '#d9822b' },
  minor: { label: 'Minor', color: '#8a93a6' }, trivial: { label: 'Trivial', color: '#c3c9d4' },
};
export const RESOLUTION: Record<string, string> = { done: 'Done', wont_do: 'Won’t do', duplicate: 'Duplicate', cannot_reproduce: 'Cannot reproduce' };
const LEVEL: Record<IssueType, number> = { epic: 0, feature: 1, story: 2, task: 2, bug: 2, subtask: 3 };
/** Can an issue of this type go under that one? (Epic › feature › story, task or bug › sub-task.) */
export const canParent = (child: IssueType, parent: IssueType | null): boolean =>
  parent === null ? child !== 'subtask' : child !== 'epic' && (child === 'subtask' ? LEVEL[parent] === 2 : LEVEL[parent] < LEVEL[child]);
/** The types an issue's parent may have. */
export const parentTypes = (child: IssueType): IssueType[] => ISSUE_TYPES.filter((t) => canParent(child, t));
/** "2h 30m" from minutes (8-hour days). */
export const duration = (m?: number | null) => {
  if (!m || m <= 0) return '0m';
  const d = Math.floor(m / 480), h = Math.floor((m % 480) / 60), mm = m % 60;
  return [d ? `${d}d` : '', h ? `${h}h` : '', mm ? `${mm}m` : ''].filter(Boolean).join(' ');
};
export interface Sprint {
  id: string; name: string; goal?: string | null; startDate?: string | null; endDate?: string | null; status: 'planned' | 'active' | 'closed';
  committedPoints?: number | null; completedPoints?: number | null; completedIssues?: number | null; startedAt?: string | null; closedAt?: string | null;
  /** What has been forgotten: not started on its day, running past its end, or never started and its dates over. */
  late?: 'not_started' | 'not_completed' | 'dates_over' | null;
}
export interface Rollup { total: number; done: number; points: number; pointsDone: number }
export interface DocRow {
  id: string; title: string; kind: 'plan' | 'doc' | 'notes' | 'file'; project?: string | null; cardId?: string | null; card?: { number: number; title: string } | null;
  pinned: boolean; archived: boolean; createdBy: string; createdAt: string; updatedBy: string; updatedAt: string; preview: string; words: number; version: number;
  /** In the Bin. */
  deleted?: boolean; deletedAt?: string | null; deletedBy?: string | null;
  /** An uploaded document. */
  file?: { name: string; mime: string; size: number } | null;
  /** This person may delete it for ever (an admin, or whoever wrote it). */
  canErase?: boolean;
  /** The folder it is in (null = the top level). */
  folderId?: string | null;
  /** team = open to everyone who can see its folder; restricted = only the owner and the people it is shared with. */
  access?: 'team' | 'restricted';
  /** What this person may do: owner | edit | comment | view. */
  role?: DocRole;
  owner?: string;
  starred?: boolean;
  /** How many people it is shared with directly. */
  people?: number;
  openComments?: number;
}
export type DocRole = 'owner' | 'edit' | 'comment' | 'view';
export const canEdit = (r?: DocRole | string) => r === 'owner' || r === 'edit' || r === undefined;
export interface FolderRow {
  id: string; name: string; parentId?: string | null; color?: string | null; access: 'team' | 'restricted'; owner: string; role: DocRole;
  /** Shown in the folder tree (every folder above it can be seen too). */
  inTree: boolean;
  /** Shared directly with this person (not theirs). */
  shared: boolean;
  people: number; items: number; createdAt: string; updatedAt: string; deleted?: boolean; deletedAt?: string | null; deletedBy?: string | null;
}
export const FOLDER_COLORS: Record<string, string> = { '': '#8a93a6', blue: '#0a72d6', green: '#0f8a5f', orange: '#d9822b', red: '#c0271e', purple: '#7b3fe4', teal: '#0e7490', grey: '#667085' };
export const DOC_KIND: Record<DocRow['kind'], string> = { plan: 'Plan', doc: 'Document', notes: 'Meeting notes', file: 'File' };
export const MAX_UPLOAD_MB = 25;
export const UPLOAD_ACCEPT = '.pdf,.doc,.docx,.xls,.xlsx,.ppt,.pptx,.csv,.txt,.jpg,.jpeg,.png,.webp,.gif';
export const fileSize = (bytes: number) => (bytes >= 1048576 ? `${(bytes / 1048576).toFixed(1)} MB` : `${Math.max(1, Math.round(bytes / 1024))} KB`);
export interface Person { agentId: string; name: string; role: string; photo?: string | null }
export interface BoardRes {
  me: string; isAdmin: boolean;
  columns: { key: Status; label: string }[];
  cards: Card[]; people: Person[]; labels: string[];
  /** Open sprints (the running one first), and progress of each epic and feature. */
  sprints?: Sprint[]; rollup?: Record<string, Rollup>;
  projects: { name: string; open: number; done: number }[];
  stats: { open: number; doing: number; overdue: number; dueToday: number; doneThisWeek: number; load: { agentId: string; open: number; overdue: number; doing: number }[] };
}

export const COLUMN_HINT: Record<Status, string> = {
  idea: 'Thoughts to plan later', todo: 'Planned, not started', doing: 'Being worked on now', review: 'Done, needs a check', done: 'Finished',
};
export const COLUMN_COLOR: Record<Status, string> = { idea: '#7b3fe4', todo: '#5a6478', doing: '#0a72d6', review: '#d9822b', done: '#0f8a5f' };
export const PRIORITY: Record<Priority, { label: string; color: string }> = {
  urgent: { label: 'Urgent', color: '#b42318' }, high: { label: 'High', color: '#d9822b' }, normal: { label: 'Normal', color: '#8a93a6' }, low: { label: 'Low', color: '#c3c9d4' },
};
export const REPEAT_LABEL: Record<Repeat, string> = { none: 'Does not repeat', daily: 'Every day', weekdays: 'Every working day (Mon–Sat)', weekly: 'Every week', monthly: 'Every month' };

/** Today in India, yyyy-MM-dd. */
export const istToday = (add = 0) => new Date(Date.now() + 5.5 * 3600e3 + add * 864e5).toISOString().slice(0, 10);

export function dueLabel(d: string): string {
  const t = istToday();
  if (d === t) return 'Today';
  if (d === istToday(1)) return 'Tomorrow';
  if (d === istToday(-1)) return 'Yesterday';
  const dt = new Date(`${d}T00:00:00Z`);
  const days = Math.round((dt.getTime() - new Date(`${t}T00:00:00Z`).getTime()) / 864e5);
  if (days > 1 && days < 7) return dt.toLocaleDateString('en-IN', { weekday: 'long', timeZone: 'UTC' });
  return dt.toLocaleDateString('en-IN', { day: 'numeric', month: 'short', timeZone: 'UTC' });
}

export const initials = (n: string) => n.split(/\s+/).filter(Boolean).slice(0, 2).map((x) => x[0]!.toUpperCase()).join('') || '?';
const AV = ['#0a72d6', '#0f8a5f', '#d9822b', '#7b3fe4', '#c2185b', '#0e7490', '#6d4c41', '#558b2f'];
export const avatarColor = (id: string) => AV[[...id].reduce((a, c) => a + c.charCodeAt(0), 0) % AV.length];
const LB = ['#e6f2fd|#0a4e94', '#e7f6ef|#0b6b4a', '#fff4e0|#8a5100', '#f3ecfd|#5b21b6', '#fdecf3|#9d174d', '#e6f6fa|#0e6178', '#f1f2f5|#4a5263'];
export const labelColors = (l: string) => { const [bg, fg] = LB[[...l].reduce((a, c) => a + c.charCodeAt(0), 0) % LB.length].split('|'); return { bg, fg }; };

const WEEK = ['sun', 'mon', 'tue', 'wed', 'thu', 'fri', 'sat'];
const MONTHS = ['jan', 'feb', 'mar', 'apr', 'may', 'jun', 'jul', 'aug', 'sep', 'oct', 'nov', 'dec'];

export interface Quick { title: string; assignees: string[]; labels: string[]; priority: Priority | null; dueDate: string | null; status: Status | null; unknown: string[] }

/**
 * Quick add: one line becomes a card.
 *   "Print camp banners @rahul #camp !high fri"  →  title, Rahul, label camp, high priority, due Friday
 * Dates: today, tomorrow, mon…sun (the next one), 12/11, 12 nov. Columns: /idea /doing /check.
 */
export function parseQuick(text: string, people: Person[]): Quick {
  const out: Quick = { title: '', assignees: [], labels: [], priority: null, dueDate: null, status: null, unknown: [] };
  const words: string[] = [];
  const toks = text.trim().split(/\s+/).filter(Boolean);
  for (let i = 0; i < toks.length; i++) {
    const w = toks[i];
    const lw = w.toLowerCase();
    if (w.startsWith('@') && w.length > 1) {
      const n = lw.slice(1);
      const p = people.find((x) => x.agentId.toLowerCase() === n) ?? people.find((x) => x.name.toLowerCase().split(/\s+/)[0] === n) ?? people.find((x) => x.name.toLowerCase().startsWith(n));
      if (p) { if (!out.assignees.includes(p.agentId)) out.assignees.push(p.agentId); } else out.unknown.push(w);
      continue;
    }
    if (w.startsWith('#') && w.length > 1) { out.labels.push(lw.slice(1)); continue; }
    if (lw === '!urgent' || lw === '!!!') { out.priority = 'urgent'; continue; }
    if (lw === '!high' || lw === '!!') { out.priority = 'high'; continue; }
    if (lw === '!low') { out.priority = 'low'; continue; }
    if (lw === '/idea') { out.status = 'idea'; continue; }
    if (lw === '/doing') { out.status = 'doing'; continue; }
    if (lw === '/check' || lw === '/review') { out.status = 'review'; continue; }
    if (lw === 'today' || lw === 'aaj') { out.dueDate = istToday(); continue; }
    if (lw === 'tomorrow' || lw === 'kal') { out.dueDate = istToday(1); continue; }
    const wd = WEEK.findIndex((d) => lw === d || lw === d + 'day' || (lw.length >= 3 && d.startsWith(lw.slice(0, 3)) && /^(sun|mon|tue|wed|thu|fri|sat)[a-z]*$/.test(lw)));
    if (wd >= 0 && /^(sun|mon|tue|wed|thu|fri|sat)/.test(lw)) {
      const todayW = new Date(`${istToday()}T00:00:00Z`).getUTCDay();
      out.dueDate = istToday(((wd - todayW + 7) % 7) || 7);
      continue;
    }
    const dm = /^(\d{1,2})[/.-](\d{1,2})$/.exec(w);
    if (dm) { out.dueDate = dateOf(Number(dm[1]), Number(dm[2]) - 1); continue; }
    if (/^\d{1,2}$/.test(w) && toks[i + 1] && MONTHS.includes(toks[i + 1].toLowerCase().slice(0, 3))) {
      out.dueDate = dateOf(Number(w), MONTHS.indexOf(toks[i + 1].toLowerCase().slice(0, 3)));
      i++;
      continue;
    }
    words.push(w);
  }
  out.title = words.join(' ');
  return out;
}

/** The next date with that day and month (this year, or next year if it has passed). */
function dateOf(day: number, month: number): string | null {
  if (month < 0 || month > 11 || day < 1 || day > 31) return null;
  const t = istToday();
  const y = Number(t.slice(0, 4));
  let d = new Date(Date.UTC(y, month, day)).toISOString().slice(0, 10);
  if (d < t) d = new Date(Date.UTC(y + 1, month, day)).toISOString().slice(0, 10);
  return d;
}
