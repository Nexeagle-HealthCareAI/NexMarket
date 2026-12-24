export type GameStatus = 'draft' | 'review' | 'live' | 'paused';

export interface GameRow {
  id: string; slug: string; title: string; template: string; specialty: string; language: string; status: GameStatus;
  questions: number; reviewedByName?: string | null; updatedAt: string;
  opened: number; played: number; finished: number; whatsapp: number;
}

export interface Question { q: string; options: string[]; answer: number; explain: string; scene: string; tip?: string | null }

export interface GameDetail {
  id: string; slug: string; title: string; template: string; specialty: string; language: string;
  doctorName: string; doctorLines: string; whatsApp: string; whatsAppText: string; askVillage: boolean;
  questions: Question[]; status: GameStatus; hasLiveCopy: boolean;
  reviewedByName?: string | null; reviewedAt?: string | null; reviewNote?: string | null;
  updatedAt: string; updatedByName?: string | null; canReview: boolean;
  places: { id: string; code: string; name: string }[];
  problems: string[]; words: string[]; scenes: string[];
}

export interface Results {
  from: string; to: string; opened: number; played: number; finished: number; whatsapp: number; shared: number;
  averageScore: number | null; questionCount: number; leads: number; arrived: number;
  byDay: { day: string; opened: number; played: number; finished: number }[];
  questions: { q: string; answered: number; right: number }[];
  byPlace: { code: string | null; name: string; opened: number; played: number; whatsapp: number }[];
  villages: { village: string; players: number }[];
  recent: { id: string; at: string; place: string; village?: string | null; score: number; answered: number; total: number; finished: boolean; whatsapp: boolean; wrong: number[] }[];
}

export const STATUS: Record<GameStatus, { label: string; tone: 'neutral' | 'warn' | 'ok' | 'info' }> = {
  draft: { label: 'Draft', tone: 'neutral' },
  review: { label: 'With the doctor', tone: 'warn' },
  live: { label: 'Live', tone: 'ok' },
  paused: { label: 'Paused', tone: 'info' },
};

/** The drawings the player page can show after an answer (public/games/penalty.html). */
export const SCENES: Record<string, string> = {
  water: 'Glass of water, urine gets lighter',
  colour: 'Three cups of urine colour',
  beer: 'Beer takes water out of the body',
  salt: 'Salt falls, a kidney stone forms',
  prostate: 'Prostate presses the urine pipe',
  hold: 'Holding urine, germs grow',
  blood: 'Blood in urine, see a doctor',
  kidney: 'Two kidneys cleaning blood',
  doctor: 'Doctor sign (general)',
};

export const TEMPLATES: Record<string, string> = {
  penalty: 'Penalty shootout (football)',
  newyear: 'New Year health check (diyas and fireworks, resolution card)',
};

export const pct = (a: number, b: number) => (b > 0 ? Math.round((a * 100) / b) : 0);

export function gameLink(slug: string, place?: string | null) {
  const origin = typeof window !== 'undefined' ? window.location.origin : '';
  return `${origin}/g/${slug}${place ? `?p=${encodeURIComponent(place)}` : ''}`;
}

export const blankQuestion = (): Question => ({ q: '', options: ['', ''], answer: 0, explain: '', scene: 'doctor' });
