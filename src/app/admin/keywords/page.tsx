'use client';

import { Suspense, useCallback, useEffect, useState } from 'react';
import Link from 'next/link';
import { useRouter, useSearchParams } from 'next/navigation';
import { ArrowLeft, CalendarDays, LayoutDashboard, List, Map as MapIcon, RefreshCw, Settings2, Target } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { canEdit, useAccess } from '@/lib/crm/access';
import { friendlyError, PageHead, Skeleton, useToast } from '@/components/crm/ui';
import { Today } from '@/components/crm/keywords/Today';
import { TopicsTab } from '@/components/crm/keywords/TopicsTab';
import { TopicView } from '@/components/crm/keywords/TopicView';
import { Districts } from '@/components/crm/keywords/Districts';
import { Plan } from '@/components/crm/keywords/Plan';
import { KeywordList } from '@/components/crm/keywords/KeywordList';
import { KwSetup } from '@/components/crm/keywords/KwSetup';
import { ActionModal } from '@/components/crm/keywords/ActionModal';
import type { KwActionRow, KwStatus, OppRes, Person } from '@/components/crm/keywords/shared';

/** In the order the work happens: what to do now, decide on topics, plan, where, and the raw words. Settings sit apart. */
const TABS = [
  { key: 'today', label: 'Today', icon: LayoutDashboard },
  { key: 'topics', label: 'Topics', icon: Target },
  { key: 'plan', label: 'Plan', icon: CalendarDays },
  { key: 'districts', label: 'Districts', icon: MapIcon },
  { key: 'words', label: 'Words', icon: List },
] as const;
type TabKey = typeof TABS[number]['key'] | 'setup';
/** Links from before the reorganisation keep working. */
const OLD: Record<string, TabKey> = { opportunities: 'topics', areas: 'districts', keywords: 'words' };

export default function KeywordsWrap() {
  return (
    <Suspense fallback={<main className="crm-page"><Skeleton h={520} /></main>}>
      <Keywords />
    </Suspense>
  );
}

/**
 * Network → Keywords: what people around the hospital search for, the topics it is missing, by district, and the pages,
 * posts, ads and camps made for each topic, followed through to patients.
 */
function Keywords() {
  const params = useSearchParams();
  const router = useRouter();
  const { access } = useAccess();
  const editable = canEdit(access, 'social') || canEdit(access, 'analytics');
  const raw = params.get('tab') ?? 'today';
  const asked = (OLD[raw] ?? raw) as TabKey;
  const tab: TabKey = asked === 'setup' || TABS.some((t) => t.key === asked) ? asked : 'today';
  const topic = params.get('topic');
  const pick = params.get('pick');
  const view = params.get('view') === 'board' ? 'board' : 'calendar';
  const [toast, showToast] = useToast();
  const [status, setStatus] = useState<KwStatus | null>(null);
  const [people, setPeople] = useState<Person[]>([]);
  const [topics, setTopics] = useState<{ id: string; name: string }[]>([]);
  const [running, setRunning] = useState<'' | 'quick' | 'planner'>('');
  const [reloadKey, setReloadKey] = useState(0);
  const [edit, setEdit] = useState<(KwActionRow & { topicName?: string }) | null>(null);

  const loadStatus = useCallback(async () => {
    try { setStatus(await crm.get<KwStatus>('/api/v1/keywords/status')); } catch { /* the tabs show their own errors */ }
  }, []);
  useEffect(() => {
    const t = setTimeout(() => {
      void loadStatus();
      crm.get<Person[]>('/api/v1/keywords/people').then(setPeople).catch(() => setPeople([]));
      crm.get<OppRes>('/api/v1/keywords/opportunities?all=true').then((r) => setTopics(r.topics.map((x) => ({ id: x.id, name: x.name })).sort((a, b) => a.name.localeCompare(b.name)))).catch(() => setTopics([]));
    }, 0);
    return () => clearTimeout(t);
  }, [loadStatus, reloadKey]);

  const go = (next: { tab?: TabKey; topic?: string | null; pick?: string | null; view?: string | null }) => {
    const sp = new URLSearchParams();
    const t = next.tab ?? tab;
    if (t !== 'today') sp.set('tab', t);
    const tp = next.topic === undefined ? topic : next.topic;
    if (tp) sp.set('topic', tp);
    const pk = next.pick === undefined ? (t === 'topics' ? pick : null) : next.pick;
    if (pk && t === 'topics') sp.set('pick', pk);
    const v = next.view === undefined ? (t === 'plan' ? view : null) : next.view;
    if (v === 'board' && t === 'plan') sp.set('view', 'board');
    router.replace(`/admin/keywords${sp.size ? `?${sp}` : ''}`, { scroll: false });
  };
  const open = (id: string) => go({ topic: id });

  const run = async (planner: boolean) => {
    setRunning(planner ? 'planner' : 'quick');
    try {
      const r = await crm.post<{ ok: boolean; keywords: number; error?: string | null; planner: boolean }>('/api/v1/keywords/run', { planner });
      showToast(r.error ? `Updated ${r.keywords} keywords. ${r.error}` : planner ? `Updated ${r.keywords} keywords with Keyword Planner.` : `Updated ${r.keywords} keywords.`);
      setReloadKey((k) => k + 1);
    } catch (e) { showToast(friendlyError(e)); } finally { setRunning(''); }
  };

  return (
    <main className="crm-page kw-page">
      <PageHead title="Keywords" sub="What people around the hospital search for, and what we are doing about it.">
        <div className="kw-actions-row">
          <Link className="crm-btn is-secondary" href="/admin/google?tab=planner">Find new ideas in Keyword Planner</Link>
          {editable && <button type="button" className="crm-btn is-secondary" disabled={!!running} onClick={() => void run(false)}><RefreshCw size={14} aria-hidden /> {running === 'quick' ? 'Refreshing…' : 'Refresh'}</button>}
          {editable && <button type="button" className="crm-btn is-secondary" disabled={!!running || !status?.google.ads} title={status?.google.ads ? undefined : 'Needs Google Ads (Google → Setup)'} onClick={() => void run(true)}>{running === 'planner' ? 'Asking Keyword Planner…' : 'Refresh volumes'}</button>}
          <button type="button" className="crm-btn is-secondary kwx-gear" aria-label="Settings: sources and topics" aria-pressed={tab === 'setup'} title="Sources and topics" onClick={() => go({ tab: 'setup', topic: null })}><Settings2 size={16} aria-hidden /></button>
        </div>
      </PageHead>
      {status && !status.google.connected && (
        <div className="ld-banner"><span><strong>Google isn&apos;t connected yet.</strong> Keywords come from Search Console, Business Profile and Google Ads. Connect them in Google → Setup; WhatsApp phrases are counted meanwhile.</span></div>
      )}
      {tab === 'setup' && !topic ? (
        <button type="button" className="wa-link kw-back" onClick={() => go({ tab: 'today' })}><ArrowLeft size={14} aria-hidden /> Back to Keywords</button>
      ) : (
        <nav className="crm-tabs" role="tablist" aria-label="Keywords">
          {TABS.map((t) => {
            const Icon = t.icon;
            return (
              <button key={t.key} type="button" role="tab" className="crm-tab" aria-selected={tab === t.key && !topic} onClick={() => go({ tab: t.key, topic: null })}>
                <Icon size={15} aria-hidden /> {t.label}{t.key === 'topics' && topics.length > 0 && <span className="kwx-count">{topics.length}</span>}
              </button>
            );
          })}
        </nav>
      )}
      <div key={reloadKey}>
        {topic ? <TopicView id={topic} people={people} editable={editable} topics={topics} onBack={() => go({ topic: null })} toast={showToast} />
          : tab === 'today' ? <Today people={people} editable={editable} onPick={(id) => go({ tab: 'topics', pick: id })} onTab={(t, v) => go({ tab: t as TabKey, view: v ?? null })} onEdit={setEdit} toast={showToast} />
            : tab === 'topics' ? <TopicsTab people={people} editable={editable} picked={pick} onPick={(id) => go({ pick: id })} onOpen={open} toast={showToast} />
              : tab === 'plan' ? <Plan view={view} onView={(v) => go({ view: v })} people={people} me={access?.agentId} editable={editable} topics={topics} onOpen={open} toast={showToast} />
                : tab === 'districts' ? <Districts onOpen={open} onPlanCamp={() => router.push('/admin/camps')} />
                  : tab === 'words' ? <KeywordList editable={editable} toast={showToast} />
                    : <KwSetup status={status} people={people} editable={editable} onChanged={() => setReloadKey((k) => k + 1)} onOpen={open} toast={showToast} />}
      </div>
      {edit && <ActionModal action={edit} people={people} onClose={() => setEdit(null)} onSaved={(m) => { setEdit(null); showToast(m); setReloadKey((k) => k + 1); }} />}
      {toast}
    </main>
  );
}
