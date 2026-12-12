/** Brand Studio: types shared by its tabs. */

export type QStatus = 'new' | 'writing' | 'waiting' | 'published' | 'dismissed';

export interface Question {
  id: string; text: string; language: string; topic: string; sources: string[]; times: number; others: string[];
  status: QStatus; answerId?: string | null; lastSeenAt: string; createdAt: string;
}

export interface QuestionsRes {
  items: Question[];
  counts: Partial<Record<QStatus, number>>;
  topics: { topic: string; n: number }[];
  week: { published: number; waiting: number; writing: number };
  collectedOn?: string | null;
  doctor: { name: string; title: string };
  canEdit: boolean; canApprove: boolean; isAdmin: boolean;
}

export interface Channel { platform: string; text: string; on: boolean }
export interface Claim { text: string; why: string }
export interface Flag { text: string; why: string }

export interface Answer {
  id: string; questionId: string; question?: string | null; questionLanguage?: string | null; topic?: string | null; times?: number | null; others: string[];
  title: string; body: string; bodies: Partial<Record<'hi' | 'bn' | 'ur', string>>; channels: Channel[]; claims: Claim[];
  status: 'draft' | 'waiting' | 'approved' | 'sent_back'; aiDrafted: boolean; version: number; note?: string | null;
  submittedAt?: string | null; approvedByName?: string | null; approvedAt?: string | null; articleId?: string | null; pagePath?: string | null; hubPostId?: string | null;
  updatedAt: string;
}

/** How a channel's words go out: posted by Social → Publish, prepared there for a person, or kept here (YouTube script, WhatsApp broadcast, Google Ads). */
export type ChannelHow = 'direct' | 'hand' | 'here';

export interface ChannelInfo { key: string; label: string; max: number; ads: boolean; how: ChannelHow; connected: boolean | null; note: string }

export interface AnswerRes { answer: Answer; flags: Flag[]; footer?: string | null; channels: ChannelInfo[]; canEdit: boolean; canApprove: boolean }

export const STATUS_LABEL: Record<QStatus, string> = {
  new: 'New', writing: 'Writing', waiting: 'Waiting for approval', published: 'Published', dismissed: 'Set aside',
};

export const STATUS_TONE: Record<QStatus, 'neutral' | 'info' | 'warn' | 'ok' | 'bad'> = {
  new: 'neutral', writing: 'info', waiting: 'warn', published: 'ok', dismissed: 'neutral',
};

export const SOURCE_LABEL: Record<string, string> = {
  search: 'Google search', whatsapp: 'WhatsApp', instagram: 'Instagram', facebook: 'Messenger', agents: 'Field agents', reviews: 'Google reviews',
  quora: 'Quora', reddit: 'Reddit', youtube: 'YouTube comments', person: 'Added by hand',
};

export const LANG_LABEL: Record<string, string> = { en: 'English', hi: 'Hindi', hinglish: 'Hinglish', bn: 'Bengali', ur: 'Urdu' };
