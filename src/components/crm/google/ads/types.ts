import { crm } from '@/lib/sync/api-client';
import { errorBody } from '@/components/crm/social/SocialAds';

export interface GRow {
  id: string; name: string; status: 'ENABLED' | 'PAUSED'; primary?: string | null; reasons: string[]; state: 'on' | 'off' | 'ended'; channel: string;
  start?: string | null; end?: string | null; dailyBudget?: number | null; sharedBudget: boolean; spend: number; clicks: number; impressions: number; calls: number;
  leads: number; byWhatsApp: number; byForm: number; byLeadForm: number; came: number; admitted: number; costPerLead?: number | null; costPerPatient?: number | null;
  draftId?: string | null;
}

export interface GDraftRow {
  id: string; name: string; goal: string; status: string; error?: string | null; reviewNote?: string | null; dailyBudget: number; startOn: string; endOn?: string | null;
  updatedAt: string; submittedAt?: string | null; maxSpend?: number | null;
}

export interface GPlace { name: string; lat: number; lng: number; km: number }
export interface GKeyword { text: string; searches?: number | null; low?: number | null; high?: number | null }
export interface GCheck { problems: string[]; warnings: string[]; passed: string[]; maxSpend: number; days: number }

export interface GDraft {
  id: string; name: string; goal: 'whatsapp' | 'form' | 'calls'; places: GPlace[]; languages: string[]; presenceOnly: boolean; keywords: GKeyword[]; negatives: string;
  headlines: string[]; descriptions: string[]; pagePath?: string | null; callButton: boolean; phone?: string | null; dailyBudget: number; maxCpc?: number | null;
  startOn: string; endOn?: string | null; status: string; reviewNote?: string | null; submittedBy?: string | null; submittedAt?: string | null;
  approvedBy?: string | null; approvedByName?: string | null; approvedAt?: string | null; startMode: string; campaignId?: string | null; error?: string | null;
  createdBy: string; createdAt: string; updatedAt: string; publishedAt?: string | null; siteUrl?: string | null; check?: GCheck | null;
}

export interface GMeta {
  ready: boolean; problem?: string | null; currency: string; account?: string | null; canEdit: boolean; canApprove: boolean; isAdmin: boolean;
  places: { name: string; lat: number; lng: number }[]; languages: { code: string; label: string }[]; pages: { path: string; visits: number }[];
  siteUrl?: string | null; phone?: string | null; webhookUrl: string; hasLeadKey: boolean; leadKey?: string | null;
}

export const STATUS_TEXT: Record<string, string> = {
  ELIGIBLE: 'Running', PAUSED: 'Paused', PENDING: 'Google is reviewing it', LIMITED: 'Running, limited', NOT_ELIGIBLE: "Can't run", ENDED: 'Ended', REMOVED: 'Removed',
};

/** Why Google isn't running a campaign, in plain words, for the reasons that come up most. */
export const REASON_TEXT: Record<string, string> = {
  CAMPAIGN_PENDING: 'not started yet', CAMPAIGN_PAUSED: 'paused', CAMPAIGN_ENDED: 'ended', BUDGET_CONSTRAINED: 'limited by its budget',
  HAS_ADS_DISAPPROVED: 'an ad was rejected by Google', HAS_ADS_LIMITED_BY_POLICY: "an ad is limited by Google's policy", MOST_ADS_UNDER_REVIEW: 'Google is reviewing the ads',
  BIDDING_STRATEGY_LIMITED: 'limited by the most-per-click', NOT_ELIGIBLE: "can't run", CAMPAIGN_DRAFT: 'still a draft',
};

export const DRAFT_STATUS: Record<string, { label: string; tone: 'ok' | 'warn' | 'bad' | 'neutral' }> = {
  draft: { label: 'Draft', tone: 'neutral' }, review: { label: 'Waiting for the doctor', tone: 'warn' }, changes: { label: 'Sent back for changes', tone: 'bad' },
  failed: { label: 'Google refused it', tone: 'bad' }, published: { label: 'On Google', tone: 'ok' },
};

export const GOAL_TEXT: Record<string, string> = { whatsapp: 'WhatsApp or call', form: 'Lead form', calls: 'Call only' };

/** Saves a daily budget; a big raise asks once more. False when the person said no. */
export async function putGBudget(id: string, daily: number): Promise<boolean> {
  try { await crm.put(`/api/v1/google/ads/campaigns/${id}/budget`, { daily }); return true; }
  catch (e) {
    const body = errorBody(e);
    if (!body?.needsConfirm) throw e;
    if (!window.confirm(body.message ?? 'That is a big raise. Save it anyway?')) return false;
    await crm.put(`/api/v1/google/ads/campaigns/${id}/budget`, { daily, confirm: true });
    return true;
  }
}

/** Google counts most letters once (some Asian scripts twice); good enough for the counters. */
export const gLen = (s: string) => [...s].length;

/** "2026-12-17 00:00:00" or "2026-12-17" as "17 Dec". */
export function gDay(s?: string | null): string {
  if (!s) return '';
  const d = new Date(`${s.slice(0, 10)}T00:00:00Z`);
  return Number.isNaN(d.getTime()) ? s : new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'UTC' }).format(d);
}
