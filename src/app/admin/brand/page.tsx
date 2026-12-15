'use client';

import { Suspense } from 'react';
import { useRouter, useSearchParams } from 'next/navigation';
import { BarChart3, CalendarDays, LayoutList, CheckCircle2, HelpCircle, Film, Megaphone, PenLine, Video } from 'lucide-react';
import { canEdit, canView, useAccess } from '@/lib/crm/access';
import { PageHead, Skeleton, useToast } from '@/components/crm/ui';
import { BrandQuestions } from '@/components/crm/brand/BrandQuestions';
import { BrandWrite } from '@/components/crm/brand/BrandWrite';
import { BrandApprovals } from '@/components/crm/brand/BrandApprovals';
import { BrandChannels } from '@/components/crm/brand/BrandChannels';
import { BrandWeekly } from '@/components/crm/brand/BrandWeekly';
import { BrandScripts } from '@/components/crm/brand/BrandScripts';
import { BrandBroadcasts } from '@/components/crm/brand/BrandBroadcasts';
import { BrandVideos } from '@/components/crm/brand/BrandVideos';

const TABS = [
  { key: 'weekly', label: 'This week', icon: CalendarDays },
  { key: 'posts', label: 'Posts by week', icon: LayoutList },
  { key: 'scripts', label: 'Video scripts', icon: Video },
  { key: 'videos', label: 'Videos', icon: Film },
  { key: 'questions', label: 'Questions', icon: HelpCircle },
  { key: 'write', label: 'Write', icon: PenLine },
  { key: 'approvals', label: 'Approvals', icon: CheckCircle2 },
  { key: 'broadcasts', label: 'Broadcasts', icon: Megaphone },
  { key: 'channels', label: 'Channels', icon: BarChart3 },
] as const;
type TabKey = typeof TABS[number]['key'];

export default function BrandWrap() {
  return (
    <Suspense fallback={<main className="crm-page"><Skeleton h={520} /></main>}>
      <Brand />
    </Suspense>
  );
}

/**
 * Brand Studio: the questions patients ask, answered by the doctor in his own name, approved by him, published on his
 * website and spread to every channel through Social → Publish, with what each channel brings in.
 */
function Brand() {
  const params = useSearchParams();
  const router = useRouter();
  const { access } = useAccess();
  const social = canView(access, 'social');
  const approver = canEdit(access, 'website_review');
  // Someone who only approves (the doctor) sees what waits for him: answers, the week's posts and his video scripts.
  const tabs = TABS.filter((t) => social || t.key === 'approvals' || t.key === 'weekly' || t.key === 'posts' || t.key === 'scripts' || t.key === 'videos');
  const asked = (params.get('tab') ?? (params.get('a') ? 'write' : social ? 'weekly' : 'approvals')) as TabKey;
  const tab: TabKey = access && !tabs.some((t) => t.key === asked) ? tabs[0]?.key ?? 'approvals' : asked;
  const answerId = params.get('a');
  const [toast, showToast] = useToast();

  const go = (next: { tab: TabKey; a?: string | null }) => {
    const sp = new URLSearchParams();
    if (next.tab !== 'weekly') sp.set('tab', next.tab);
    if (next.a) sp.set('a', next.a);
    router.replace(`/admin/brand${sp.size ? `?${sp}` : ''}`, { scroll: false });
  };

  if (access && !social && !approver) {
    return <main className="crm-page"><PageHead title="Brand Studio" sub="You don't have access to this page. An admin can give it in Users & roles." /></main>;
  }

  return (
    <main className="crm-page bs-page">
      <PageHead title="Brand Studio" sub="Two posts a week on every platform, the doctor's weekly video, and answers to the questions patients really ask, all approved by him." />
      <nav className="crm-tabs" role="tablist" aria-label="Brand Studio">
        {tabs.map((t) => {
          const Icon = t.icon;
          return (
            <button key={t.key} type="button" role="tab" className="crm-tab" aria-selected={tab === t.key} onClick={() => go({ tab: t.key, a: t.key === 'write' ? answerId : null })}>
              <Icon size={15} aria-hidden /> {t.label}
            </button>
          );
        })}
      </nav>
      {tab === 'questions' && <BrandQuestions toast={showToast} onOpen={(id) => go({ tab: 'write', a: id })} />}
      {tab === 'write' && <BrandWrite answerId={answerId} toast={showToast} onBack={() => go({ tab: 'questions' })} onSent={() => go({ tab: 'questions' })} />}
      {tab === 'approvals' && <BrandApprovals toast={showToast} onOpen={social ? (id) => go({ tab: 'write', a: id }) : undefined} />}
      {tab === 'weekly' && <BrandWeekly toast={showToast} onAllPosts={() => go({ tab: 'posts' })} />}
      {tab === 'posts' && <BrandWeekly key="posts" view="posts" toast={showToast} />}
      {tab === 'scripts' && <BrandScripts toast={showToast} />}
      {tab === 'videos' && <BrandVideos toast={showToast} />}
      {tab === 'broadcasts' && <BrandBroadcasts />}
      {tab === 'channels' && <BrandChannels />}
      {toast}
    </main>
  );
}
