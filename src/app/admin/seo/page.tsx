'use client';

import { Suspense, useState } from 'react';
import { useRouter, useSearchParams } from 'next/navigation';
import { FileSearch, LayoutDashboard, MapPin, RefreshCw, TrendingUp } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { canEdit, useAccess } from '@/lib/crm/access';
import { ErrorBox, friendlyError, PageHead, Skeleton, useLoader, useToast } from '@/components/crm/ui';
import { SeoToday } from '@/components/crm/seo/Today';
import { SeoRanks } from '@/components/crm/seo/Ranks';
import { SeoPages } from '@/components/crm/seo/Pages';
import { SeoSpeedCard } from '@/components/crm/seo/Speed';
import { SeoListingTab, type ListingData } from '@/components/crm/seo/Listing';
import type { PagesData, RanksData, TodayData } from '@/components/crm/seo/shared';

const TABS = [
  { key: 'today', label: 'Today', icon: LayoutDashboard },
  { key: 'ranks', label: 'Ranks', icon: TrendingUp },
  { key: 'pages', label: 'Pages', icon: FileSearch },
  { key: 'listing', label: 'Google listing', icon: MapPin },
] as const;
type TabKey = typeof TABS[number]['key'];

export default function SeoWrap() {
  return <Suspense fallback={<main className="crm-page"><Skeleton h={520} /></main>}><Seo /></Suspense>;
}

function TodayTab({ toast, reloadKey }: { toast: (m: string) => void; reloadKey: number }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<TodayData>('/api/v1/seo/today'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <SeoToday data={data} onChanged={() => void reload()} toast={toast} />;
}

function RanksTab({ toast, editable, reloadKey }: { toast: (m: string) => void; editable: boolean; reloadKey: number }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<RanksData>('/api/v1/seo/ranks?weeks=12'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <SeoRanks data={data} editable={editable} onChanged={() => void reload()} toast={toast} />;
}

function PagesTab({ reloadKey, editable, isAdmin, toast }: { reloadKey: number; editable: boolean; isAdmin: boolean; toast: (m: string) => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<PagesData>('/api/v1/seo/pages'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <div className="seo-today"><SeoSpeedCard editable={editable} isAdmin={isAdmin} toast={toast} /><SeoPages data={data} /></div>;
}

function ListingTab({ toast, canSend, reloadKey }: { toast: (m: string) => void; canSend: boolean; reloadKey: number }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<ListingData>('/api/v1/seo/listing'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <SeoListingTab data={data} canSend={canSend} onChanged={() => void reload()} toast={toast} />;
}

/** SEO for Dr Md Taquedis Noori: one score, what to do first, ranks by town and every page's problems. */
function Seo() {
  const params = useSearchParams();
  const router = useRouter();
  const { access } = useAccess();
  const editable = canEdit(access, 'website');
  const canSend = canEdit(access, 'whatsapp');
  const raw = params.get('tab') ?? 'today';
  const tab: TabKey = TABS.some((t) => t.key === raw) ? (raw as TabKey) : 'today';
  const [toast, showToast] = useToast();
  const [busy, setBusy] = useState(false);
  const [reloadKey, setReloadKey] = useState(0);

  const crawl = async () => {
    setBusy(true);
    try {
      if (tab === 'listing') {
        const r = await crm.post<{ problems: string[] }>('/api/v1/seo/listing/refresh');
        showToast(r.problems.length ? `Listing read; ${r.problems.length} part(s) Google didn't answer for.` : 'Listing read from Google.');
      } else {
        const r = await crm.post<{ pages: number; withIssues: number }>('/api/v1/seo/crawl');
        showToast(`Checked ${r.pages} pages; ${r.withIssues} need work.`);
      }
      setReloadKey((k) => k + 1);
    } catch (e) { showToast(friendlyError(e)); } finally { setBusy(false); }
  };

  return (
    <main className="crm-page">
      <PageHead title="SEO: Dr Md Taquedis Noori" sub="How well Google shows Dr Noori across Seemanchal, Uttar Dinajpur, Malda and Madhepura, and what to fix first.">
        {editable && <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => void crawl()}><RefreshCw size={15} aria-hidden className={busy ? 'an-spin' : ''} /> {tab === 'listing' ? (busy ? 'Reading…' : 'Read the listing now') : busy ? 'Checking… (a minute or two)' : 'Check the website now'}</button>}
      </PageHead>
      <nav className="crm-tabs" role="tablist" aria-label="SEO">
        {TABS.map((t) => {
          const Icon = t.icon;
          return <button key={t.key} type="button" role="tab" className="crm-tab" aria-selected={tab === t.key} onClick={() => router.replace(`/admin/seo?tab=${t.key}`)}><Icon size={15} aria-hidden /> {t.label}</button>;
        })}
      </nav>
      {tab === 'today' && <TodayTab toast={showToast} reloadKey={reloadKey} />}
      {tab === 'ranks' && <RanksTab toast={showToast} editable={editable} reloadKey={reloadKey} />}
      {tab === 'pages' && <PagesTab reloadKey={reloadKey} editable={editable} isAdmin={!!access?.isAdmin} toast={showToast} />}
      {tab === 'listing' && <ListingTab toast={showToast} canSend={canSend} reloadKey={reloadKey} />}
      {toast}
    </main>
  );
}
