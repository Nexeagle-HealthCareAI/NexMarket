'use client';

import Link from 'next/link';
import { useEffect } from 'react';
import { CalendarCheck, CheckCircle2, Clapperboard, Globe, MessageCircle, PhoneCall, Star, UserPlus, type LucideIcon } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Skeleton, useLoader } from '@/components/crm/ui';

interface TodayItem { key: string; title: string; sub: string; where: string; href: string; act: string; tone: 'bad' | 'warn' | 'info'; count: number }
interface TodayRes {
  name?: string | null; today: string; items: TodayItem[];
  kpis?: { comingToday: number; comingTomorrow: number; enquiries: number; enquiriesBefore: number; came: number; cameShare: number } | null;
}

const ICONS: Record<string, LucideIcon> = {
  wa: MessageCircle, callbacks: PhoneCall, visits: CalendarCheck, visits_tomorrow: CalendarCheck, new_leads: UserPlus, videos: Clapperboard, videos_approve: Clapperboard,
  answers: CheckCircle2, pages_review: Globe, pages_publish: Globe, reviews: Star,
};

function greeting() {
  const h = new Date().getHours();
  return h < 12 ? 'Good morning' : h < 17 ? 'Good afternoon' : 'Good evening';
}

/** Today: what needs someone now, from every part of NexMarket, most urgent first. */
export default function TodayPage() {
  const { data, error, loading, reload } = useLoader(() => crm.get<TodayRes>('/api/v1/today'), []);
  useEffect(() => {
    const t = setInterval(() => void reload(), 60_000);
    return () => clearInterval(t);
  }, [reload]);

  const first = data?.name?.trim().split(/\s+/)[0];
  const date = new Date().toLocaleDateString('en-IN', { weekday: 'long', day: 'numeric', month: 'long' });
  const k = data?.kpis;
  const diff = k ? k.enquiries - k.enquiriesBefore : 0;

  return (
    <main className="crm-page td-page">
      <header className="td-head">
        <span className="td-date">{date}</span>
        <h1 className="td-hello">{greeting()}{first ? `, ${first}` : ''}</h1>
      </header>

      {error && !data && <ErrorBox message={error} onRetry={reload} />}
      {loading && !data && <Skeleton h={420} />}

      {data && k && (
        <section className="td-kpis" aria-label="Today in numbers">
          <div className="crm-card td-kpi"><span>Coming today</span><strong>{k.comingToday}</strong><em>{k.comingTomorrow ? `${k.comingTomorrow} tomorrow` : 'None set for tomorrow'}</em></div>
          <div className="crm-card td-kpi"><span>New enquiries, 7 days</span><strong>{k.enquiries}</strong>
            <em className={diff > 0 ? 'is-up' : diff < 0 ? 'is-down' : ''}>{diff === 0 ? 'Same as the week before' : `${diff > 0 ? 'Up' : 'Down'} ${Math.abs(diff)} on the week before`}</em></div>
          <div className="crm-card td-kpi"><span>Came to the hospital</span><strong>{k.came}</strong><em>{k.enquiries ? `${k.cameShare}% of this week's enquiries` : 'No enquiries this week yet'}</em></div>
          <div className="crm-card td-kpi"><span>Need you now</span><strong>{data.items.length}</strong><em>{data.items.length ? 'Listed below' : 'All clear'}</em></div>
        </section>
      )}

      {data && (
        <section className="crm-card td-list" aria-labelledby="td-now">
          <h2 id="td-now" className="crm-h">Needs you now</h2>
          {data.items.length === 0 && <p className="td-clear"><CheckCircle2 size={18} aria-hidden /> Nothing is waiting for you. New messages, visits and approvals show up here as they come.</p>}
          <ul>
            {data.items.map((i) => {
              const Icon = ICONS[i.key] ?? CheckCircle2;
              return (
                <li key={i.key} className={`td-item is-${i.tone}`}>
                  <span className="td-ic"><Icon size={18} aria-hidden /></span>
                  <span className="td-tx"><strong>{i.title}</strong>{i.sub && <span>{i.sub}</span>}</span>
                  <span className="td-where">{i.where}</span>
                  <Link className="td-act" href={i.href}>{i.act}</Link>
                </li>
              );
            })}
          </ul>
        </section>
      )}
    </main>
  );
}
