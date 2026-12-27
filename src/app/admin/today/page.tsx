'use client';

import Link from 'next/link';
import { useEffect } from 'react';
import { CalendarCheck, CheckCircle2, Clapperboard, Globe, MessageCircle, PhoneCall, Star, UserPlus, type LucideIcon } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Skeleton, useLoader, useToast } from '@/components/crm/ui';
import { canView, useAccess } from '@/lib/crm/access';
import { ContentWeek } from '@/components/crm/content/ContentWeek';
import { useT } from '@/lib/i18n';

interface TodayItem { key: string; title: string; sub: string; where: string; href: string; act: string; tone: 'bad' | 'warn' | 'info'; count: number }
interface TodayRes {
  name?: string | null; today: string; items: TodayItem[];
  kpis?: { comingToday: number; comingTomorrow: number; enquiries: number; enquiriesBefore: number; came: number; cameShare: number } | null;
}

const ICONS: Record<string, LucideIcon> = {
  wa: MessageCircle, callbacks: PhoneCall, visits: CalendarCheck, visits_tomorrow: CalendarCheck, new_leads: UserPlus, videos: Clapperboard, videos_approve: Clapperboard,
  answers: CheckCircle2, pages_review: Globe, pages_publish: Globe, reviews: Star, content_late: Clapperboard, content_due: Clapperboard,
};

function greeting() {
  const h = new Date().getHours();
  return h < 12 ? 'Good morning' : h < 17 ? 'Good afternoon' : 'Good evening';
}

interface SetupBrief { done: number; total: number; finished: boolean; steps: { key: string; name: string; done: boolean; skipped: boolean }[] }
interface PlanBrief { plan?: string | null; daysLeft?: number | null; trialOver: boolean }

/** For admins until set-up is finished: how far it got and what is left. Also a note when the free trial is ending. */
function SetupCard() {
  const { t } = useT();
  const s = useLoader(() => crm.get<SetupBrief>('/api/v1/setup'), []);
  const p = useLoader(() => crm.get<PlanBrief>('/api/v1/plan'), []);
  const plan = p.data;
  const left = s.data?.steps.filter((x) => !x.done && !x.skipped) ?? [];
  return (
    <>
      {plan?.plan === 'trial' && (plan.trialOver || (plan.daysLeft ?? 99) <= 7) && (
        <section className={`crm-card td-setup${plan.trialOver ? ' is-bad' : ''}`} aria-label={t('Your plan')}>
          <div className="td-setup-tx">
            <strong>{plan.trialOver ? t('Your free trial has ended') : t('{n} days left in your free trial', { n: plan.daysLeft ?? 0 })}</strong>
            <span>{plan.trialOver ? t('Replies and reminders to patients still go. New broadcasts and new people wait until NexEagle sets a plan.') : t('Ask NexEagle to choose a plan before it ends.')}</span>
          </div>
          <Link className="crm-btn is-secondary" href="/admin/plan">{t('See plans')}</Link>
        </section>
      )}
      {s.data && !s.data.finished && (
        <section className="crm-card td-setup" aria-label={t('Finish setting up')}>
          <div className="td-setup-tx">
            <strong>{t('Finish setting up · {done} of {total} done', { done: s.data.done, total: s.data.total })}</strong>
            <span>{t('Left:')} {left.map((x) => t(x.name)).join(', ')}</span>
          </div>
          <span className="td-setup-bar" role="img" aria-label={t('{done} of {total} done', { done: s.data.done, total: s.data.total })}><i style={{ width: `${Math.round((s.data.done / s.data.total) * 100)}%` }} /></span>
          <Link className="crm-btn" href="/admin/setup">{t('Carry on')}</Link>
        </section>
      )}
    </>
  );
}

/** Today: what needs someone now, from every part of NexMarket, most urgent first. */
export default function TodayPage() {
  const { t, lang } = useT();
  const { access } = useAccess();
  const [toast, showToast] = useToast();
  const { data, error, loading, reload } = useLoader(() => crm.get<TodayRes>('/api/v1/today'), []);
  useEffect(() => {
    const t = setInterval(() => void reload(), 60_000);
    return () => clearInterval(t);
  }, [reload]);

  const first = data?.name?.trim().split(/\s+/)[0];
  const date = new Date().toLocaleDateString(lang === 'hi' ? 'hi-IN' : lang === 'bn' ? 'bn-IN' : 'en-IN', { weekday: 'long', day: 'numeric', month: 'long' });
  const k = data?.kpis;
  const diff = k ? k.enquiries - k.enquiriesBefore : 0;

  return (
    <main className="crm-page td-page">
      {toast}
      <header className="td-head">
        <span className="td-date">{date}</span>
        <h1 className="td-hello">{t(greeting())}{first ? `, ${first}` : ''}</h1>
      </header>

      {access?.isAdmin && <SetupCard />}

      {error && !data && <ErrorBox message={error} onRetry={reload} />}
      {loading && !data && <Skeleton h={420} />}

      {data && k && (
        <section className="td-kpis" aria-label={t('Today in numbers')}>
          <div className="crm-card td-kpi"><span>{t('Coming today')}</span><strong>{k.comingToday}</strong><em>{k.comingTomorrow ? t('{n} tomorrow', { n: k.comingTomorrow }) : t('None set for tomorrow')}</em></div>
          <div className="crm-card td-kpi"><span>{t('New enquiries, 7 days')}</span><strong>{k.enquiries}</strong>
            <em className={diff > 0 ? 'is-up' : diff < 0 ? 'is-down' : ''}>{diff === 0 ? t('Same as the week before') : diff > 0 ? t('Up {n} on the week before', { n: Math.abs(diff) }) : t('Down {n} on the week before', { n: Math.abs(diff) })}</em></div>
          <div className="crm-card td-kpi"><span>{t('Came to the hospital')}</span><strong>{k.came}</strong><em>{k.enquiries ? t('{pct}% of this week’s enquiries', { pct: k.cameShare }) : t('No enquiries this week yet')}</em></div>
          <div className="crm-card td-kpi"><span>{t('Need you now')}</span><strong>{data.items.length}</strong><em>{data.items.length ? t('Listed below') : t('All clear')}</em></div>
        </section>
      )}

      {data && (
        <section className="crm-card td-list" aria-labelledby="td-now">
          <h2 id="td-now" className="crm-h">{t('Needs you now')}</h2>
          {data.items.length === 0 && <p className="td-clear"><CheckCircle2 size={18} aria-hidden /> {t('Nothing is waiting for you. New messages, visits and approvals show up here as they come.')}</p>}
          <ul>
            {data.items.map((i) => {
              const Icon = ICONS[i.key] ?? CheckCircle2;
              return (
                <li key={i.key} className={`td-item is-${i.tone}`}>
                  <span className="td-ic"><Icon size={18} aria-hidden /></span>
                  <span className="td-tx"><strong>{t(i.title)}</strong>{i.sub && <span>{t(i.sub)}</span>}</span>
                  <span className="td-where">{t(i.where)}</span>
                  <Link className="td-act" href={i.href}>{t(i.act)}</Link>
                </li>
              );
            })}
          </ul>
        </section>
      )}

      {access && (canView(access, 'social') || canView(access, 'work')) && <ContentWeek toast={showToast} />}
    </main>
  );
}
