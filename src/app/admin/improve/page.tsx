'use client';

import { Suspense, useState } from 'react';
import { useRouter, useSearchParams } from 'next/navigation';
import { BookOpenCheck, Gauge, NotebookPen } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { useAccess } from '@/lib/crm/access';
import { ErrorBox, PageHead, Skeleton, useLoader, useToast } from '@/components/crm/ui';
import { TodayView } from '@/components/crm/improve/Today';
import { PlaybooksView } from '@/components/crm/improve/Playbooks';
import { LessonsView } from '@/components/crm/improve/Lessons';
import type { BookRow, DayStat, Entry, Scorecard } from '@/components/crm/improve/shared';

const RANGES = [{ d: 1, label: 'Yesterday' }, { d: 7, label: '7 days' }, { d: 14, label: '14 days' }, { d: 28, label: '28 days' }];
const TABS = [
  { key: 'today', label: 'How we did', icon: Gauge },
  { key: 'playbooks', label: 'Playbooks', icon: BookOpenCheck },
  { key: 'lessons', label: 'Lessons', icon: NotebookPen },
] as const;
type TabKey = typeof TABS[number]['key'];

export default function ImproveWrap() {
  return <Suspense fallback={<main className="crm-page"><Skeleton h={520} /></main>}><Improve /></Suspense>;
}

function TodayTab({ days }: { days: number }) {
  const sc = useLoader(() => crm.get<Scorecard>(`/api/v1/improve/scorecard?days=${days}`), [days]);
  const hist = useLoader(() => crm.get<DayStat[]>('/api/v1/improve/history?days=60'), []);
  if (sc.loading && !sc.data) return <div className="im-today"><Skeleton h={120} /><Skeleton h={110} /><Skeleton h={300} /></div>;
  if (sc.error || !sc.data) return <ErrorBox message={sc.error ?? 'Could not load.'} onRetry={() => void sc.reload()} />;
  return <TodayView data={sc.data} history={hist.data ?? []} />;
}

/** Improve: how the marketing did (measured on patients who came), the playbooks the automated jobs follow, and what was learnt. */
function Improve() {
  const params = useSearchParams();
  const router = useRouter();
  const { access } = useAccess();
  const [toast, showToast] = useToast();
  const [days, setDays] = useState(7);
  const [tick, setTick] = useState(0);
  const raw = params.get('tab') ?? 'today';
  const tab: TabKey = TABS.some((t) => t.key === raw) ? (raw as TabKey) : 'today';
  const canDecide = !!access && (access.isAdmin || access.role.replace(/[\s_]/g, '').toLowerCase() === 'marketingmanager');
  // Counts on the tabs: proposals waiting and changes due for a check.
  const books = useLoader(() => crm.get<BookRow[]>('/api/v1/improve/playbooks'), [tick]);
  const ledger = useLoader(() => crm.get<Entry[]>('/api/v1/improve/ledger?due=true'), [tick]);
  const badge: Partial<Record<TabKey, number>> = { playbooks: books.data?.filter((b) => b.proposed).length ?? 0, lessons: ledger.data?.length ?? 0 };
  const go = (t: TabKey) => router.replace(t === 'today' ? '/admin/improve' : `/admin/improve?tab=${t}`);

  return (
    <main className="crm-page im-page">
      <PageHead title="Improve" sub="Each day: see where patients are lost, change one rule, check it two weeks later.">
        {tab === 'today' && (
          <div className="im-range" role="radiogroup" aria-label="Period">
            {RANGES.map((r) => <button key={r.d} type="button" role="radio" aria-checked={days === r.d} className="im-range-btn" onClick={() => setDays(r.d)}>{r.label}</button>)}
          </div>
        )}
      </PageHead>
      <div className="crm-tabs" role="tablist" aria-label="Improve">
        {TABS.map((t) => (
          <button key={t.key} type="button" role="tab" className="crm-tab" aria-selected={tab === t.key} onClick={() => go(t.key)}>
            <t.icon size={15} aria-hidden="true" style={{ verticalAlign: -2, marginRight: 6 }} />{t.label}
            {(badge[t.key] ?? 0) > 0 && <span className="im-tab-count" aria-label={`${badge[t.key]} waiting`}>{badge[t.key]}</span>}
          </button>
        ))}
      </div>
      <div className="im-body">
        {tab === 'today' && <TodayTab days={days} />}
        {tab === 'playbooks' && <PlaybooksView canDecide={canDecide} toast={showToast} onChanged={() => setTick((x) => x + 1)} />}
        {tab === 'lessons' && <LessonsView />}
      </div>
      {toast}
    </main>
  );
}
