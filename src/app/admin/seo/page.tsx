'use client';

import { Suspense, useState } from 'react';
import { useRouter, useSearchParams } from 'next/navigation';
import { Bot, CircleHelp, FileSearch, FileText, LayoutDashboard, Link2, MapPin, RefreshCw, ShieldCheck, TrendingUp } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { canEdit, doc, OrgFirst, practice, useAccess } from '@/lib/crm/access';
import { ErrorBox, friendlyError, PageHead, Skeleton, useLoader, useToast } from '@/components/crm/ui';
import { SeoToday } from '@/components/crm/seo/Today';
import { SeoRanks } from '@/components/crm/seo/Ranks';
import { SeoPages } from '@/components/crm/seo/Pages';
import { SeoQuestionsTab, type QuestionsData } from '@/components/crm/seo/Questions';
import { SeoSpeedCard } from '@/components/crm/seo/Speed';
import { SeoListingTab, type ListingData } from '@/components/crm/seo/Listing';
import { SeoListingExtras, type ListingExtrasData } from '@/components/crm/seo/ListingExtras';
import { SeoAuthorityTab, type AuthorityData } from '@/components/crm/seo/Authority';
import { SeoLinksCard, SeoMapCard } from '@/components/crm/seo/Maps';
import { SeoAiTab, type AiData } from '@/components/crm/seo/AiAnswers';
import { SeoComplianceTab, type ComplianceData } from '@/components/crm/seo/Compliance';
import { SeoReportView, monthText, type ReportData } from '@/components/crm/seo/Report';
import type { PagesData, RanksData, TodayData } from '@/components/crm/seo/shared';

const TABS = [
  { key: 'today', label: 'Today', icon: LayoutDashboard },
  { key: 'ranks', label: 'Ranks', icon: TrendingUp },
  { key: 'questions', label: 'Questions', icon: CircleHelp },
  { key: 'pages', label: 'Pages', icon: FileSearch },
  { key: 'listing', label: 'Google listing', icon: MapPin },
  { key: 'authority', label: 'Authority', icon: Link2 },
  { key: 'ai', label: 'AI answers', icon: Bot },
  { key: 'rules', label: 'Rules check', icon: ShieldCheck },
  { key: 'report', label: 'Reports', icon: FileText },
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

function RanksTab({ toast, editable, isAdmin, reloadKey }: { toast: (m: string) => void; editable: boolean; isAdmin: boolean; reloadKey: number }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<RanksData>('/api/v1/seo/ranks?weeks=12'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <div className="seo-today"><SeoMapCard editable={editable} isAdmin={isAdmin} toast={toast} /><SeoRanks data={data} editable={editable} onChanged={() => void reload()} toast={toast} /></div>;
}

function QuestionsTab({ reloadKey }: { reloadKey: number }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<QuestionsData>('/api/v1/seo/questions'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <SeoQuestionsTab data={data} />;
}

function PagesTab({ reloadKey, editable, isAdmin, toast }: { reloadKey: number; editable: boolean; isAdmin: boolean; toast: (m: string) => void }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<PagesData>('/api/v1/seo/pages'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <div className="seo-today"><SeoSpeedCard editable={editable} isAdmin={isAdmin} toast={toast} /><SeoPages data={data} /></div>;
}

function ListingTab({ toast, canSend, editable, canPublish, reloadKey }: { toast: (m: string) => void; canSend: boolean; editable: boolean; canPublish: boolean; reloadKey: number }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<ListingData & ListingExtrasData>('/api/v1/seo/listing'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <div className="seo-today"><SeoListingTab data={data} canSend={canSend} onChanged={() => void reload()} toast={toast} /><SeoListingExtras data={data} editable={editable} canPublish={canPublish} onChanged={() => void reload()} toast={toast} /></div>;
}

function AuthorityTab({ toast, editable, reloadKey }: { toast: (m: string) => void; editable: boolean; reloadKey: number }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<AuthorityData>('/api/v1/seo/authority'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <div className="seo-today"><SeoAuthorityTab data={data} editable={editable} onChanged={() => void reload()} toast={toast} /><SeoLinksCard /></div>;
}

function AiTab({ toast, editable, reloadKey }: { toast: (m: string) => void; editable: boolean; reloadKey: number }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<AiData>('/api/v1/seo/ai'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <SeoAiTab data={data} editable={editable} onChanged={() => void reload()} toast={toast} />;
}

function RulesTab({ reloadKey }: { reloadKey: number }) {
  const { data, error, loading, reload } = useLoader(() => crm.get<ComplianceData>('/api/v1/seo/compliance'), [reloadKey]);
  if (loading && !data) return <Skeleton h={420} />;
  if (error || !data) return <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} />;
  return <SeoComplianceTab data={data} />;
}

/** The last 12 months, newest first (India time). */
function lastMonths() {
  const now = new Date(Date.now() + 5.5 * 3600 * 1000);
  return Array.from({ length: 12 }, (_, i) => {
    const d = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth() - i, 1));
    return `${d.getUTCFullYear()}-${String(d.getUTCMonth() + 1).padStart(2, '0')}`;
  });
}

function ReportTab({ toast, reloadKey }: { toast: (m: string) => void; reloadKey: number }) {
  const months = lastMonths();
  const [month, setMonth] = useState(months[0]);
  const { data, error, loading, reload } = useLoader(() => crm.get<ReportData>(`/api/v1/seo/report?month=${month}`), [reloadKey, month]);
  return (
    <div className="seo-today">
      <div className="seo-filters">
        <select className="crm-input" value={month} onChange={(e) => setMonth(e.target.value)} aria-label="Month">{months.map((m) => <option key={m} value={m}>{monthText(m)}</option>)}</select>
      </div>
      {loading && !data ? <Skeleton h={420} /> : error || !data ? <ErrorBox message={error ?? 'Could not load.'} onRetry={() => void reload()} /> : <SeoReportView data={data} toast={toast} />}
    </div>
  );
}

/** SEO for the doctor (Departments & doctors → Names): one score, what to do first, ranks by town and every page's problems. */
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
      <PageHead title={`SEO: ${practice().doctor || practice().hospital}`} sub={`How well Google shows ${doc()}${OrgFirst() ? ' across Seemanchal, Uttar Dinajpur, Malda and Madhepura' : ' in the towns you track'}, and what to fix first.`}>
        {editable && (tab === 'today' || tab === 'pages' || tab === 'listing' || tab === 'ranks') && <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => void crawl()}><RefreshCw size={15} aria-hidden className={busy ? 'an-spin' : ''} /> {tab === 'listing' ? (busy ? 'Reading…' : 'Read the listing now') : busy ? 'Checking… (a minute or two)' : 'Check the website now'}</button>}
      </PageHead>
      <nav className="crm-tabs" role="tablist" aria-label="SEO">
        {TABS.map((t) => {
          const Icon = t.icon;
          return <button key={t.key} type="button" role="tab" className="crm-tab" aria-selected={tab === t.key} onClick={() => router.replace(`/admin/seo?tab=${t.key}`)}><Icon size={15} aria-hidden /> {t.label}</button>;
        })}
      </nav>
      {tab === 'today' && <TodayTab toast={showToast} reloadKey={reloadKey} />}
      {tab === 'ranks' && <RanksTab toast={showToast} editable={editable} isAdmin={!!access?.isAdmin} reloadKey={reloadKey} />}
      {tab === 'questions' && <QuestionsTab reloadKey={reloadKey} />}
      {tab === 'pages' && <PagesTab reloadKey={reloadKey} editable={editable} isAdmin={!!access?.isAdmin} toast={showToast} />}
      {tab === 'listing' && <ListingTab toast={showToast} canSend={canSend} editable={editable} canPublish={canEdit(access, 'website_publish')} reloadKey={reloadKey} />}
      {tab === 'authority' && <AuthorityTab toast={showToast} editable={editable} reloadKey={reloadKey} />}
      {tab === 'ai' && <AiTab toast={showToast} editable={editable} reloadKey={reloadKey} />}
      {tab === 'rules' && <RulesTab reloadKey={reloadKey} />}
      {tab === 'report' && <ReportTab toast={showToast} reloadKey={reloadKey} />}
      {toast}
    </main>
  );
}
