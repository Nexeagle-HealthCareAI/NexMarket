'use client';

import { Check } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, PageHead, Skeleton, useLoader } from '@/components/crm/ui';
import { useT } from '@/lib/i18n';

interface PlanDef { key: string; name: string; for: string; people?: number | null; centres?: number | null; broadcastsPerMonth?: number | null; includes: string[] }
interface PlanRes {
  plan?: string | null; name?: string | null; trialEndsAt?: string | null; daysLeft?: number | null; trialOver: boolean;
  limits?: { people?: number | null; centres?: number | null; broadcastsPerMonth?: number | null } | null;
  use: { people: number; centres: number; broadcastsThisMonth: number };
  plans: PlanDef[];
}

const n = (v: number) => v.toLocaleString('en-IN');

/** Settings › Plan: what the clinic is on, what it uses against its limits, and every plan side by side. No payment here. */
export default function PlanPage() {
  const { t } = useT();
  const { data, error, loading, reload } = useLoader(() => crm.get<PlanRes>('/api/v1/plan'), []);

  const meters = data ? [
    { label: 'People who can sign in', used: data.use.people, max: data.limits?.people },
    { label: 'Centres', used: data.use.centres, max: data.limits?.centres },
    { label: 'Broadcast messages this month', used: data.use.broadcastsThisMonth, max: data.limits?.broadcastsPerMonth },
  ] : [];

  const sub = !data ? '' : !data.plan ? t('No limits are set for your organisation.')
    : data.trialOver ? t('Your free trial has ended. New broadcasts and new people wait until NexEagle sets a plan; replies and reminders to patients still go.')
    : data.plan === 'trial' ? t('You’re on the free trial: {days} days left. To change plan, ask NexEagle; online payment comes later.', { days: data.daysLeft ?? 0 })
    : t('You’re on the {plan} plan. To change it, ask NexEagle.', { plan: t(data.name ?? '') });

  return (
    <main className="crm-page pl-page">
      <PageHead title={t('Your plan')} sub={sub} />
      {error && <ErrorBox message={error} onRetry={reload} />}
      {loading && !data && <Skeleton h={300} />}
      {data && (
        <>
          <section className="crm-card pl-use" aria-label={t('What you use')}>
            {meters.map((m) => {
              const pct = m.max ? Math.min(100, Math.round((m.used / m.max) * 100)) : 0;
              return (
                <div key={m.label} className="pl-meter">
                  <span className="crm-sub">{t(m.label)}</span>
                  <strong>{m.max ? `${n(m.used)} / ${n(m.max)}` : n(m.used)}</strong>
                  {m.max ? (
                    <span className="pl-bar" role="img" aria-label={t('{pct}% used', { pct })}><i className={pct >= 80 ? 'is-warn' : undefined} style={{ width: `${pct}%` }} /></span>
                  ) : <small className="crm-sub">{t('No limit')}</small>}
                </div>
              );
            })}
          </section>

          <div className="pl-grid">
            {data.plans.map((p) => (
              <section key={p.key} className={`crm-card pl-card${p.key === data.plan ? ' is-current' : ''}`} aria-labelledby={`pl-${p.key}`}>
                <div className="pl-card-top">
                  <h2 id={`pl-${p.key}`} className="crm-h2">{t(p.name)}</h2>
                  {p.key === data.plan && <span className="pl-current">{t('Current')}</span>}
                </div>
                <p className="crm-sub">{t(p.for)}</p>
                <ul className="pl-list">
                  {p.includes.map((i) => <li key={i}><Check size={15} aria-hidden /> {t(i)}</li>)}
                </ul>
                <small className="crm-sub pl-price">{p.key === 'trial' ? t('30 days, then pick a plan') : t('Price set by NexEagle')}</small>
              </section>
            ))}
          </div>

          <section className="crm-card pl-note">
            <h2 className="crm-h2">{t('When a limit is reached')}</h2>
            <p>{t('Nothing stops working for patients: reminders, replies and Memo keep going. Only new broadcasts and new people wait until the plan changes or the month turns.')}</p>
          </section>
        </>
      )}
    </main>
  );
}
