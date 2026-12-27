'use client';

import { Suspense, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import Link from 'next/link';
import { useRouter, useSearchParams } from 'next/navigation';
import {
  AlertTriangle, ArrowLeft, ArrowRightLeft, BarChart3, CalendarCheck, Check, CheckCheck, Clock, FileText, Inbox, Lock, MessageCircle, Phone, PhoneCall, Plus, QrCode, Search, Send,
  StickyNote, TrendingUp, UserPlus, X,
} from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { brandDoctor, canEdit, orgName, useAccess, place } from '@/lib/crm/access';
import { useLiveEvents, useNow } from '@/lib/crm/live';
import { useAgentStore } from '@/store/agent-store';
import { Pager } from '@/components/crm/Pager';
import { QrPosterModal, type QrPosterInfo } from '@/components/crm/QrPoster';
import { Empty, ErrorBox, friendlyError, initials, Modal, PageHead, Pill, Skeleton, useToast, type Tone } from '@/components/crm/ui';
import { PLACEHOLDERS, WaMedia } from '@/components/crm/wa/WaInbox';
import { LeadProgress, PeriodBar, PERIODS, periodQuery, type PeriodPick } from '@/components/crm/leads/LeadProgress';
import { HmsBookings, HmsBookModal } from '@/components/crm/leads/HmsBook';
import { HmsPanel } from '@/components/crm/hms/HmsPanel';
import { VisitDay, VisitsStrip } from '@/components/crm/leads/Visits';
import { FollowUpCard } from '@/components/crm/leads/FollowUp';
import { ConsentCard } from '@/components/crm/leads/Consent';
import { AbhaCard } from '@/components/crm/leads/Abha';
import { SendToCentre } from '@/components/crm/chain/SendToCentre';
import { useChain } from '@/lib/crm/chain';

import { t as tx, useLang } from '@/lib/i18n';
// ─── Types ───
interface Lead {
  id: string; name: string; phone: string;
  source: string; sourceLabel: string; sourceRef?: string | null;
  partnerClientId?: string | null; partnerName?: string | null;
  department?: string | null; status: string; lostReason?: string | null;
  ownerId?: string | null; ownerName?: string | null;
  note?: string | null; lastMessage?: string | null; unread: number; optOut: boolean;
  createdAt: string; lastActivityAt: string; firstResponseAt?: string | null; lastInboundAt?: string | null;
  windowOpen: boolean;
  visitOn?: string | null; visitTime?: string | null; visitDoctor?: string | null; remindedEveAt?: string | null; remindedMorningAt?: string | null;
  followUpOn?: string | null; followUpReason?: string | null; recallSentAt?: string | null; followUpBooked?: boolean;
  surgeryStage?: string | null; surgeryWhat?: string | null; surgeryStageAt?: string | null;
  abhaNumber?: string | null; abhaAddress?: string | null; abhaConsentAt?: string | null;
}
interface ListRes {
  items: Lead[]; total: number; page: number; pageSize: number;
  counts: Record<string, number>; overdue: number; unread: number; replyTargetMinutes: number; whatsappConfigured: boolean;
}
interface Summary {
  today: number; month: number; period?: { key: string; label: string; from: string; to: string }; booked: number; arrived: number; admitted: number; medianReplyMinutes: number | null;
  bySource: { source: string; label: string; n: number; arrived: number }[];
}
interface TimelineItem { id: string; at: string; type: 'activity' | 'message'; kind: string; msgType?: string | null; text: string; status?: string | null; error?: string | null; by?: string | null; byName?: string | null; media?: { mime?: string | null; file?: string | null } | null }
interface Detail {
  lead: Lead;
  partner?: { clientId: string; name: string; role: string; phone?: string | null; referralCode?: string | null } | null;
  referral?: { clientId: string; status: string } | null;
  timeline: TimelineItem[];
  touches?: { at: string; channel: string; kind: string; first: boolean; content?: string | null; contentKind?: string | null; code?: string | null; broadcast?: string | null; ref?: string | null; detail?: string | null; heard?: string | null }[];
  /** They phoned or walked in and nobody has written down where they heard of us. */
  askHeard?: boolean;
  windowOpen: boolean; windowClosesAt?: string | null; whatsappConfigured: boolean; templateReady: boolean;
}
interface Person { agentId: string; name: string; role: string; photoUrl?: string | null; open: number }

// ─── Labels ───
const LEAD_STATUSES: { key: string; label: string; tone: Tone }[] = [
  { key: 'new', label: 'New', tone: 'warn' },
  { key: 'contacted', label: 'Contacted', tone: 'info' },
  { key: 'appointment', label: 'Appointment', tone: 'accent' },
  { key: 'arrived', label: 'Arrived', tone: 'ok' },
  { key: 'admitted', label: 'Admitted', tone: 'ok' },
  { key: 'lost', label: 'Not interested', tone: 'neutral' },
];
const statusOf = (k: string) => LEAD_STATUSES.find((s) => s.key === k) ?? LEAD_STATUSES[0];
const TABS = [{ key: 'open', label: 'Open' }, ...LEAD_STATUSES.map((s) => ({ key: s.key, label: s.label })), { key: '', label: 'All' }];
const SOURCES: { key: string; label: string }[] = [
  { key: 'whatsapp', label: 'WhatsApp' }, { key: 'partner_qr', label: 'Partner QR' }, { key: 'partner', label: 'Partner' },
  { key: 'ad', label: 'Ad' }, { key: 'camp', label: 'Camp' }, { key: 'missed_call', label: 'Missed call' },
  { key: 'desk', label: 'Call to desk' }, { key: 'walk_in', label: 'Walk-in' }, { key: 'agent', label: 'Field agent' }, { key: 'web', label: 'Website' },
  { key: 'fb_form', label: 'Facebook form' }, { key: 'ig_form', label: 'Instagram form' }, { key: 'facebook', label: 'Facebook message' }, { key: 'instagram', label: 'Instagram message' },
  { key: 'google_listing', label: 'Google search / Maps' }, { key: 'google_ads', label: 'Google ad' }, { key: 'link', label: 'Tracked link' },
];
const LOST_REASONS = ['Went elsewhere', 'Too far / travel', 'Cost', 'Not reachable', 'Only an enquiry', 'Wrong number'];

const timeFmt = new Intl.DateTimeFormat('en-IN', { hour: 'numeric', minute: '2-digit', timeZone: 'Asia/Kolkata' });
const dayFmt = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'Asia/Kolkata' });
const istDay = (iso: string) => new Date(new Date(iso).getTime() + 5.5 * 3600e3).toISOString().slice(0, 10);
function when(iso: string) {
  const today = istDay(new Date().toISOString());
  return istDay(iso) === today ? timeFmt.format(new Date(iso)) : dayFmt.format(new Date(iso));
}
function mins(n: number) {
  if (n < 1) return 'under a minute';
  if (n < 60) return `${Math.round(n)} min`;
  if (n < 1440) return `${Math.floor(n / 60)} h ${Math.round(n % 60)} min`;
  return `${Math.round(n / 1440)} days`;
}
const showPhone = (p: string) => (p.length === 12 && p.startsWith('91') ? `+91 ${p.slice(2, 7)} ${p.slice(7)}` : p);

export default function LeadsWrap() {
  useLang();
  return (
    <Suspense fallback={<main className="crm-page"><Skeleton h={520} /></main>}>
      <LeadsPage />
    </Suspense>
  );
}

function LeadsPage() {
  useLang();
  const params = useSearchParams();
  const router = useRouter();
  const selected = params.get('id');
  const { access } = useAccess();
  const editable = canEdit(access, 'desk') || canEdit(access, 'whatsapp');

  const [tab, setTab] = useState('open');
  const [source, setSource] = useState('');
  const [q, setQ] = useState('');
  const [qDebounced, setQDebounced] = useState('');
  const [mine, setMine] = useState(false);
  const [unassigned, setUnassigned] = useState(false);
  const [page, setPage] = useState(1);
  const [size, setSize] = useState(25);
  const [list, setList] = useState<ListRes | null>(null);
  const [summary, setSummary] = useState<Summary | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [ping, setPing] = useState(0);
  const [adding, setAdding] = useState(false);
  const [campQr, setCampQr] = useState(false);
  const [period, setPeriod] = useState<PeriodPick>({ key: 'month' });
  const [onlyPeriod, setOnlyPeriod] = useState(false);
  const [showProgress, setShowProgress] = useState(false);
  const periodQs = periodQuery(period);
  const periodLabel = period.key === 'custom' ? (summary?.period?.label ?? tx("Picked dates")) : PERIODS.find((p) => p.key === period.key)?.label ?? tx("This month");
  const [toast, showToast] = useToast();

  useEffect(() => { const t = setTimeout(() => setQDebounced(q.trim()), 300); return () => clearTimeout(t); }, [q]);
  const qs = useMemo(() => {
    const sp = new URLSearchParams({ page: String(page), pageSize: String(size) });
    if (tab) sp.set('status', tab);
    if (source) sp.set('source', source);
    if (qDebounced) sp.set('q', qDebounced);
    if (mine) sp.set('mine', 'true');
    if (unassigned) sp.set('unassigned', 'true');
    const base = sp.toString();
    return onlyPeriod ? `${base}&${periodQs}` : base;
  }, [tab, source, qDebounced, mine, unassigned, page, size, onlyPeriod, periodQs]);

  const load = useCallback(async () => {
    try {
      const r = await crm.get<ListRes>(`/api/v1/leads?${qs}`);
      setList(r);
      setError(null);
    } catch (e) { setError(friendlyError(e)); }
  }, [qs]);
  const loadSummary = useCallback(() => {
    crm.get<Summary>(`/api/v1/leads/summary?${periodQs}`).then(setSummary).catch(() => undefined);
  }, [periodQs]);
  useEffect(() => {
    const first = setTimeout(() => void load(), 0);
    const t = setInterval(() => { if (!document.hidden) void load(); }, 20000);
    return () => { clearTimeout(first); clearInterval(t); };
  }, [load]);
  useEffect(() => { const t = setTimeout(loadSummary, 0); return () => clearTimeout(t); }, [loadSummary]);

  // A WhatsApp message or a new lead: refresh the list and the open conversation.
  const onEvent = useCallback((e: { kind: string }) => {
    if (e.kind === 'lead') { void load(); loadSummary(); setPing((n) => n + 1); }
  }, [load, loadSummary]);
  useLiveEvents(onEvent);

  const open = (id: string | null) => router.replace(id ? `/admin/leads?id=${id}` : '/admin/leads', { scroll: false });
  const resetPage = <T,>(fn: (v: T) => void) => (v: T) => { fn(v); setPage(1); };
  const now = useNow(30000);
  const target = list?.replyTargetMinutes ?? 15;
  const changed = useCallback(() => { void load(); loadSummary(); }, [load, loadSummary]);

  return (
    <main className={`crm-page ld-page${selected ? ' has-sel' : ''}`}>
      <PageHead title={tx("Leads inbox")} sub={tx("Everyone who might become a patient: WhatsApp messages, partner QR codes, camps, ads and calls to the desk. Reply fast, give each lead an owner, and follow it until they arrive.")}>
        <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
          <button type="button" className="crm-btn is-secondary" aria-pressed={showProgress} onClick={() => setShowProgress(!showProgress)}><BarChart3 size={16} aria-hidden /> {showProgress ? tx("Hide progress") : tx("Progress")}</button>
          <Link className="crm-btn is-secondary" href="/admin/leads/insights"><TrendingUp size={16} aria-hidden />{" "}{tx("Conversion")}</Link>
          <button type="button" className="crm-btn is-secondary" onClick={() => setCampQr(true)}><QrCode size={16} aria-hidden />{" "}{tx("Camp / poster QR")}</button>
          {editable && <button type="button" className="crm-btn" onClick={() => setAdding(true)}><Plus size={16} aria-hidden />{" "}{tx("Add lead")}</button>}
        </div>
      </PageHead>

      <div className="ld-top">
      {list && !list.whatsappConfigured && (
        <div className="ld-banner">
          <MessageCircle size={18} aria-hidden />
          <span><strong>{tx("WhatsApp isn't connected yet.")}</strong>{' '}{tx("Add calls, walk-ins and camp sign-ups here now. Once the {a}'s WhatsApp Business number is connected, every message to it lands here too, and you can reply from this page.", { a: tx(place()) })}
            {access?.isAdmin ? <> <Link href="/admin/whatsapp?tab=setup" style={{ fontWeight: 700 }}>{tx("Set up WhatsApp →")}</Link></> : tx(" An admin can connect it in WhatsApp → Account setup.")}</span>
        </div>
      )}

      <PeriodBar value={period} onChange={(p) => { setPeriod(p); setPage(1); }} label={tx("Period for the numbers")} />
      {showProgress && <LeadProgress period={period} />}

      <section className="ld-kpis" aria-label={periodLabel}>
        <Kpi label={tx("New today")} value={summary?.today} />
        <Kpi label={tx("Leads: {a}", { a: tx(periodLabel).toLowerCase() })} value={summary?.month} />
        <Kpi label={tx("Booked")} value={summary?.booked} sub={summary && summary.month ? tx("{a}% of leads", { a: Math.round((summary.booked / summary.month) * 100) }) : undefined} />
        <Kpi label={tx("Arrived")} value={summary?.arrived} sub={summary && summary.month ? tx("{a}% of leads", { a: Math.round((summary.arrived / summary.month) * 100) }) : undefined} tone="ok" />
        <Kpi label={tx("Typical first reply")} value={summary ? (summary.medianReplyMinutes == null ? '–' : mins(summary.medianReplyMinutes)) : undefined}
          sub={tx("Target: under {a} min", { a: target })} tone={summary?.medianReplyMinutes != null && summary.medianReplyMinutes > target ? 'bad' : undefined} />
      </section>

      {summary && summary.bySource.length > 0 && (
        <div className="crm-chips ld-sources" role="group" aria-label={tx("Filter by source")}>
          <button type="button" className="crm-chip" aria-pressed={!source} onClick={() => resetPage(setSource)('')}>{tx("All sources")}</button>
          {summary.bySource.map((s) => (
            <button key={s.source} type="button" className="crm-chip" aria-pressed={source === s.source} onClick={() => resetPage(setSource)(source === s.source ? '' : s.source)}
              title={tx("{a} in {b}, {c} arrived", { a: s.n, b: tx(periodLabel).toLowerCase(), c: s.arrived })}>
              {tx(s.label)} <span className="ld-chip-n">{s.n}</span>
            </button>
          ))}
        </div>
      )}

      {list && list.overdue > 0 && tab !== 'lost' && (
        <button type="button" className="ld-overdue" onClick={() => { setTab('new'); setPage(1); }}>
          <AlertTriangle size={17} aria-hidden />
          <span><strong>{tx(list.overdue === 1 ? '{n} lead has waited over {m} minutes' : '{n} leads have waited over {m} minutes', { n: list.overdue, m: target })}</strong>{" "}{tx("without a reply. People who hear back quickly are far more likely to come.")}</span>
          <span className="ld-overdue-go">{tx("Show them →")}</span>
        </button>
      )}

      <VisitsStrip ping={ping} editable={editable} onOpen={(id) => open(id)} onChanged={changed} toast={showToast} />

      </div>

      {error && <ErrorBox message={error} onRetry={load} />}

      <div className={`ld-shell${selected ? ' has-sel' : ''}`}>
        <aside className="ld-list" aria-label={tx("Leads")}>
          <div className="crm-tabs ld-tabs" role="tablist">
            {TABS.map((t) => (
              <button key={t.key || 'all'} type="button" role="tab" className="crm-tab" aria-selected={tab === t.key} onClick={() => { setTab(t.key); setPage(1); }}>
                {tx(t.label)}
                {t.key === 'open' && list ? <span className="ld-tab-n">{(list.counts.new ?? 0) + (list.counts.contacted ?? 0) + (list.counts.appointment ?? 0)}</span>
                  : t.key && list?.counts[t.key] ? <span className="ld-tab-n">{list.counts[t.key]}</span> : null}
              </button>
            ))}
          </div>
          <div className="ld-filters">
            <label className="ch-search" style={{ margin: 0, flex: 1 }}>
              <Search size={16} aria-hidden />
              <span className="crm-sr">{tx("Search leads")}</span>
              <input value={q} onChange={(e) => { setQ(e.target.value); setPage(1); }} placeholder={tx("Name, phone, camp or department")} />
            </label>
            <button type="button" className="crm-chip" aria-pressed={mine} onClick={() => { setMine(!mine); setUnassigned(false); setPage(1); }}>{tx("Mine")}</button>
            <button type="button" className="crm-chip" aria-pressed={onlyPeriod} onClick={() => { setOnlyPeriod(!onlyPeriod); setPage(1); }} title={tx("Only leads that came in during the period above")}>{tx('Came {a}', { a: tx(periodLabel).toLowerCase() })}</button>
            <button type="button" className="crm-chip" aria-pressed={unassigned} onClick={() => { setUnassigned(!unassigned); setMine(false); setPage(1); }}>{tx("Nobody's")}</button>
          </div>
          {!list ? <div style={{ padding: 12 }}><Skeleton h={320} /></div> : list.items.length === 0 ? (
            <div style={{ padding: 16 }}>
              <Empty title={tab === 'open' && !qDebounced && !source ? tx("No open leads") : tx("No leads match")}>
                <span className="crm-sub">{list.whatsappConfigured ? tx("New WhatsApp messages appear here as they arrive.") : tx("Add one with “Add lead”, or share a partner’s QR code.")}</span>
              </Empty>
            </div>
          ) : (
            <ul className="ld-rows">
              {list.items.map((l) => {
                const waiting = l.status === 'new' && !l.firstResponseAt ? (now - new Date(l.createdAt).getTime()) / 60000 : null;
                const st = statusOf(l.status);
                return (
                  <li key={l.id}>
                    <button type="button" className="ld-row" aria-current={l.id === selected ? 'true' : undefined} onClick={() => open(l.id)}>
                      <span className={`ld-av src-${l.source}`} aria-hidden>{l.name.startsWith('+') ? <Phone size={16} /> : initials(l.name)}</span>
                      <span className="ld-row-main">
                        <span className="ld-row-top">
                          <strong>{l.name}</strong>
                          <span className={l.unread ? 'is-unread' : undefined}>{when(l.lastActivityAt)}</span>
                        </span>
                        <span className="ld-row-mid">
                          <span className="ld-preview">{l.lastMessage ?? l.note ?? l.sourceLabel}</span>
                          {l.unread > 0 && <span className="ch-badge" aria-label={`${l.unread} unread`}>{l.unread}</span>}
                        </span>
                        <span className="ld-row-tags">
                          <Pill tone={st.tone}>{tx(st.label)}</Pill>
                          <span className="ld-src">{l.partnerName ? `via ${l.partnerName}` : l.sourceLabel}</span>
                          {waiting != null && <span className={`ld-wait${waiting > target ? ' is-late' : ''}`}><Clock size={12} aria-hidden /> {mins(waiting)}</span>}
                          <span className="ld-owner">{l.ownerName ?? tx("Nobody yet")}</span>
                        </span>
                      </span>
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
          {list && <Pager page={page} pages={Math.max(1, Math.ceil(list.total / size))} total={list.total} size={size} onPage={setPage} onSize={(n) => { setSize(n); setPage(1); }} noun="leads" compact />}
        </aside>
        <section className="ld-pane" aria-label={tx("Lead")}>
          {selected ? <LeadPane key={selected} id={selected} ping={ping} editable={editable} onBack={() => open(null)} onChanged={changed} toast={showToast} /> : (
            <div className="ch-empty">
              <Inbox size={22} aria-hidden />
              <strong>{tx("Pick a lead")}</strong>
              <span>{tx("See their WhatsApp messages, reply, give them an owner and move them along until they arrive at the {a}.", { a: tx(place()) })}</span>
            </div>
          )}
        </section>
      </div>
      {adding && <AddLead onClose={() => setAdding(false)} onAdded={(id, existed) => { setAdding(false); changed(); open(id); showToast(existed ? tx("They were already a lead: added to theirs.") : tx("Lead added.")); }} />}
      {campQr && <CampQr onClose={() => setCampQr(false)} />}
      {toast}
    </main>
  );
}

function Kpi({ label, value, sub, tone }: { label: string; value?: number | string; sub?: string; tone?: 'ok' | 'bad' }) {
  useLang();
  return (
    <div className={`crm-card ld-kpi${tone ? ` is-${tone}` : ''}`}>
      <span className="crm-kpi-label">{label}</span>
      {value === undefined ? <Skeleton h={28} w={70} /> : <span className="ld-kpi-value">{value}</span>}
      {sub && <span className="ld-kpi-sub">{sub}</span>}
    </div>
  );
}

// ─── One lead ───
function LeadPane({ id, ping, editable, onBack, onChanged, toast }: {
  id: string; ping: number; editable: boolean; onBack: () => void; onChanged: () => void; toast: (m: string) => void;
}) {
  useLang();
  const me = useAgentStore((s) => s.agentId);
  const { access } = useAccess();
  const [d, setD] = useState<Detail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [people, setPeople] = useState<Person[]>([]);
  const [depts, setDepts] = useState<string[]>([]);
  const [modeRaw, setMode] = useState<'wa' | 'note' | 'call'>('wa');
  const clock = useNow(60000);
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const [lostOpen, setLostOpen] = useState(false);
  const [qr, setQr] = useState<QrPosterInfo | null>(null);
  const [booking, setBooking] = useState(false);
  const [sending, setSending] = useState(false);
  const chain = useChain();
  const otherCentres = (chain?.centres ?? []).filter((c) => !c.current && c.status === 'active').length;
  const [hmsPing, setHmsPing] = useState(0);
  const bodyRef = useRef<HTMLDivElement>(null);
  const count = useRef(0);

  const load = useCallback(async () => {
    try {
      const r = await crm.get<Detail>(`/api/v1/leads/${id}`);
      setD(r);
      setError(null);
      if (r.lead.unread > 0) void crm.post(`/api/v1/leads/${id}/read`).then(onChanged).catch(() => undefined);
    } catch (e) { setError(friendlyError(e)); }
  }, [id, onChanged]);
  useEffect(() => {
    const first = setTimeout(() => void load(), 0);
    const t = setInterval(() => { if (!document.hidden) void load(); }, 8000);
    return () => { clearTimeout(first); clearInterval(t); };
  }, [load]);
  useEffect(() => { if (ping) { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); } }, [ping, load]);
  useEffect(() => {
    crm.get<Person[]>('/api/v1/leads/people').then(setPeople).catch(() => undefined);
    crm.get<{ name: string; isActive?: boolean }[]>('/api/v1/departments').then((x) => setDepts(x.filter((y) => y.isActive !== false).map((y) => y.name))).catch(() => undefined);
  }, []);
  useEffect(() => {
    const n = d?.timeline.length ?? 0;
    // Scroll the conversation itself (not the page) to the newest message.
    if (n !== count.current) { count.current = n; const el = bodyRef.current; if (el) el.scrollTop = el.scrollHeight; }
  }, [d]);
  // No WhatsApp yet, or they've opted out: start on a note instead.
  const waUsable = !!d && d.whatsappConfigured && !d.lead.optOut;
  const mode = !waUsable && modeRaw === 'wa' ? 'note' : modeRaw;

  const patch = async (body: Record<string, unknown>, ok?: string) => {
    setBusy(true);
    try { await crm.patch(`/api/v1/leads/${id}`, body); await load(); onChanged(); if (ok) toast(ok); }
    catch (e) { toast(friendlyError(e)); }
    finally { setBusy(false); }
  };
  const send = async () => {
    const body = text.trim();
    if (!body && mode !== 'wa') return;
    setBusy(true);
    try {
      if (mode === 'wa') {
        if (!body) return;
        await crm.post(`/api/v1/leads/${id}/whatsapp`, { text: body });
      } else {
        await crm.post(`/api/v1/leads/${id}/notes`, { text: body, kind: mode === 'call' ? 'call' : 'note' });
      }
      setText('');
      await load();
      onChanged();
    } catch (e) { toast(friendlyError(e)); }
    finally { setBusy(false); }
  };
  const template = async () => {
    setBusy(true);
    try { await crm.post(`/api/v1/leads/${id}/whatsapp/template`); await load(); onChanged(); toast(tx("Follow-up sent.")); }
    catch (e) { toast(friendlyError(e)); }
    finally { setBusy(false); }
  };
  const partnerQr = async () => {
    if (!d?.partner) return;
    try {
      const r = await crm.get<{ code: string; name: string; message: string; waLink: string | null; displayPhone?: string | null; hospital: string }>(`/api/v1/partners/${encodeURIComponent(d.partner.clientId)}/referral-link`);
      setQr({ title: r.name, sub: tx("Referral code {a}", { a: r.code }), waLink: r.waLink, message: r.message, displayPhone: r.displayPhone, hospital: r.hospital });
    } catch (e) { toast(friendlyError(e)); }
  };

  if (error && !d) return <div style={{ padding: 16 }}><ErrorBox message={error} onRetry={load} /></div>;
  if (!d) return <div style={{ padding: 16 }}><Skeleton h={420} /></div>;
  const l = d.lead;
  const closesIn = d.windowClosesAt ? Math.max(0, (new Date(d.windowClosesAt).getTime() - clock) / 60000) : 0;

  // Day separators.
  const rows: ({ day: string } | TimelineItem)[] = [];
  let lastDay = '';
  for (const t of d.timeline) {
    const day = istDay(t.at);
    if (day !== lastDay) { rows.push({ day: t.at }); lastDay = day; }
    rows.push(t);
  }

  return (
    <div className="ch-conv">
      <header className="ch-head ld-head">
        <button type="button" className="ch-icon ch-back" onClick={onBack} aria-label={tx("Back to leads")}><ArrowLeft size={18} /></button>
        <span className={`ld-av src-${l.source}`} aria-hidden>{l.name.startsWith('+') ? <Phone size={16} /> : initials(l.name)}</span>
        <span style={{ minWidth: 0, flex: 1 }}>
          <strong className="ld-name">{l.name}</strong>
          <span className="crm-cell-sub" style={{ display: 'block' }}>
            {showPhone(l.phone)} · {tx(l.sourceLabel)}{l.sourceRef && !l.partnerName ? `: ${l.sourceRef}` : ''}{tx(" · since ")}{when(l.createdAt)}
          </span>
        </span>
        <a className="ld-head-btn" href={`tel:+${l.phone}`} title={tx("Call")}><PhoneCall size={16} aria-hidden /> <span>{tx("Call")}</span></a>
        <a className="ld-head-btn" href={`https://wa.me/${l.phone}`} target="_blank" rel="noreferrer" title={tx("Open in WhatsApp on this computer")}><MessageCircle size={16} aria-hidden /> <span>{tx("WhatsApp")}</span></a>
        {editable && <button type="button" className="ld-head-btn" style={{ border: 0, cursor: 'pointer' }} onClick={() => setBooking(true)} title={tx("Book an OPD appointment in 1HMS")}><CalendarCheck size={16} aria-hidden /> <span>{tx("Book in 1HMS")}</span></button>}
        {editable && otherCentres > 0 && <button type="button" className="ld-head-btn" style={{ border: 0, cursor: 'pointer' }} onClick={() => setSending(true)} title={tx("Send this patient to another centre of the chain")}><ArrowRightLeft size={16} aria-hidden /> <span>{tx("Send to centre")}</span></button>}
      </header>
      <HmsBookings leadId={l.id} ping={ping + hmsPing} editable={editable} onChanged={() => { void load(); onChanged(); }} toast={toast} />
      <HmsPanel phone={l.phone} leadId={l.id} name={l.name} editable={editable} toast={toast} onChanged={() => { void load(); onChanged(); }} />

      <div className="ld-facts">
        <div className="ld-steps" role="group" aria-label={tx("Status")}>
          {LEAD_STATUSES.map((s) => (
            <button key={s.key} type="button" className={`ld-step tone-${s.tone}`} aria-pressed={l.status === s.key} disabled={!editable || busy}
              onClick={() => (s.key === 'lost' ? setLostOpen(true) : s.key !== l.status && void patch({ status: s.key }, tx("Marked {a}.", { a: s.label.toLowerCase() })))}>
              {l.status === s.key && <Check size={13} aria-hidden />}{tx(s.label)}
            </button>
          ))}
        </div>
        <div className="ld-fact-row">
          <VisitDay lead={l} editable={editable} onSaved={() => { void load(); onChanged(); }} toast={toast} />
        </div>
        <div className="ld-fact-row">
          <FollowUpCard lead={l} editable={editable} onSaved={() => { void load(); onChanged(); }} toast={toast} />
        </div>
        <div className="ld-fact-row">
          <AbhaCard key={`abha-${l.id}`} leadId={l.id} number={l.abhaNumber} address={l.abhaAddress} consentAt={l.abhaConsentAt} editable={editable} onSaved={() => { void load(); onChanged(); }} toast={toast} />
        </div>
        <div className="ld-fact-row">
          <ConsentCard key={l.id} leadId={l.id} phone={l.phone} editable={editable} isAdmin={!!access?.isAdmin} onChanged={() => { void load(); onChanged(); }} toast={toast} />
        </div>
        <div className="ld-fact-row">
          <label className="ld-fact">
            <span>{tx("Owner")}</span>
            <select className="crm-select" value={l.ownerId ?? ''} disabled={!editable || busy} onChange={(e) => void patch({ ownerId: e.target.value }, e.target.value ? tx("Owner changed.") : tx("Unassigned."))}>
              <option value="">{tx("Nobody yet")}</option>
              {people.map((p) => <option key={p.agentId} value={p.agentId}>{p.agentId === me ? tx("Me ({a})", { a: p.name }) : p.name}{p.open ? tx(" · {a} open", { a: p.open }) : ''}</option>)}
              {l.ownerId && !people.some((p) => p.agentId === l.ownerId) && <option value={l.ownerId}>{l.ownerName ?? l.ownerId}</option>}
            </select>
          </label>
          <label className="ld-fact">
            <span>{tx("Department")}</span>
            <input className="crm-input" list="ld-depts" defaultValue={l.department ?? ''} key={l.department ?? ''} disabled={!editable || busy} placeholder={tx("e.g. Orthopaedics")}
              onBlur={(e) => { if (e.target.value.trim() !== (l.department ?? '')) void patch({ department: e.target.value.trim() }); }} />
            <datalist id="ld-depts">{depts.map((x) => <option key={x} value={x} />)}</datalist>
          </label>
          <div className="ld-fact">
            <span>{tx("Partner")}</span>
            {d.partner ? (
              <span className="ld-partner">
                <Link href={`/admin/partners?id=${encodeURIComponent(d.partner.clientId)}`}>{d.partner.name}</Link>
                <button type="button" className="nt-link" onClick={() => void partnerQr()} title={tx("This partner's QR code")}><QrCode size={14} aria-hidden /></button>
              </span>
            ) : <span className="crm-sub">{tx("None")}</span>}
          </div>
          <div className="ld-fact">
            <span>{tx("First reply")}</span>
            {l.firstResponseAt ? <strong>{mins((new Date(l.firstResponseAt).getTime() - new Date(l.createdAt).getTime()) / 60000)}</strong> : <span className="ld-wait is-late">{tx("Not yet")}</span>}
          </div>
        </div>
        {d.askHeard && editable && <AskHeard id={id} onSaved={(m) => { toast(m); void load(); }} />}
        {d.touches && d.touches.length > 0 && (
          <div className="ld-touches" aria-label={tx("Where they came from")}>
            <span className="ld-touches-h">{tx("Came from")}</span>
            {d.touches.map((t, i) => (
              <span key={i} className={`ld-touch${t.first ? ' is-first' : ''}`} title={`${new Date(t.at).toLocaleString('en-IN', { timeZone: 'Asia/Kolkata' })}${t.ref ? ` · ${t.ref}` : ''}`}>
                {t.first && <strong>First: </strong>}{touchLabel(t)}
              </span>
            ))}
          </div>
        )}
        {d.referral && <span className="crm-sub ld-ref-note"><Check size={13} aria-hidden />{' '}{tx("On the Referral desk as {a}'s patient", { a: d.partner?.name ?? tx('the partner') })} · <Link href="/admin/referrals?tab=desk">{tx("Open desk")}</Link></span>}
        {l.status === 'lost' && l.lostReason && <span className="crm-sub">Reason: {l.lostReason}</span>}
      </div>

      <div className="ch-body ld-body" role="log" aria-live="polite" ref={bodyRef}>
        <div className="ch-secure"><Lock size={12} aria-hidden /> {l.optOut ? tx("They asked not to get WhatsApp messages. Call them instead.") : d.whatsappConfigured ? tx("WhatsApp messages with the {a}’s number. Everyone on the desk sees this conversation.", { a: tx(place()) }) : tx("Notes and calls about this lead. WhatsApp messages will show here once it’s connected.")}</div>
        {rows.map((r, i) => 'day' in r ? <div key={`d${i}`} className="ch-day"><span>{dayLabelOf(r.day)}</span></div>
          : r.type === 'message' ? <WaBubble key={r.id} m={r} /> : <ActivityLine key={r.id} a={r} />)}
      </div>

      {editable && (
        <footer className="ch-compose ld-compose">
          <div className="ld-modes" role="tablist" aria-label={tx("What to add")}>
            <button type="button" role="tab" aria-selected={mode === 'wa'} disabled={!waUsable} onClick={() => setMode('wa')}><MessageCircle size={14} aria-hidden />{" "}{tx("WhatsApp")}</button>
            <button type="button" role="tab" aria-selected={mode === 'call'} onClick={() => setMode('call')}><PhoneCall size={14} aria-hidden />{" "}{tx("Log a call")}</button>
            <button type="button" role="tab" aria-selected={mode === 'note'} onClick={() => setMode('note')}><StickyNote size={14} aria-hidden />{" "}{tx("Note")}</button>
            {mode === 'wa' && waUsable && (
              <span className={`ld-window${d.windowOpen ? '' : ' is-closed'}`}>
                <Clock size={13} aria-hidden /> {d.windowOpen ? tx("Reply window closes in {a}", { a: mins(closesIn) }) : tx("Reply window closed")}
              </span>
            )}
          </div>
          {mode === 'wa' && waUsable && !d.windowOpen ? (
            <div className="ld-closed">
              <span>WhatsApp only lets businesses send a free-text message within 24 hours of the person&apos;s last message. Send the approved follow-up message instead; when they reply, you can chat again.</span>
              <button type="button" className="crm-btn is-sm" disabled={busy || !d.templateReady} onClick={() => void template()}><Send size={15} aria-hidden />{" "}{tx("Send follow-up")}</button>
              {!d.templateReady && <span className="crm-sub" style={{ fontSize: 12 }}>{tx("The follow-up template isn't approved yet.")}</span>}
            </div>
          ) : (
            <div className="ch-compose-row">
              <label className="crm-sr" htmlFor="ld-input">{mode === 'wa' ? tx("WhatsApp message") : mode === 'call' ? tx("What happened on the call") : tx("Note")}</label>
              <textarea id="ld-input" rows={1} value={text} maxLength={mode === 'wa' ? 4000 : 2000}
                placeholder={mode === 'wa' ? tx("Reply on WhatsApp…") : mode === 'call' ? tx("e.g. Spoke to her son, coming Monday for knee OPD") : tx("Add a note for the desk")}
                onChange={(e) => setText(e.target.value)}
                onKeyDown={(e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); void send(); } }} />
              <button type="button" className="ch-send" aria-label={mode === 'wa' ? tx("Send on WhatsApp") : tx("Save")} disabled={!text.trim() || busy} onClick={() => void send()}>
                {mode === 'wa' ? <Send size={18} /> : <Check size={18} />}
              </button>
            </div>
          )}
          {mode === 'wa' && waUsable && d.windowOpen && (
            <div className="ld-quick" aria-label={tx("Quick replies")}>
              {quick().map((qr2) => <button key={qr2} type="button" className="crm-chip" onClick={() => setText(qr2)}>{qr2.length > 34 ? qr2.slice(0, 34) + '…' : qr2}</button>)}
            </div>
          )}
        </footer>
      )}

      {sending && <SendToCentre leadId={l.id} name={l.name} onClose={() => setSending(false)}
        onSent={(to) => { setSending(false); void load(); onChanged(); toast(tx("Sent to {a}. It is in their Leads inbox now.", { a: to })); }} />}
      {booking && <HmsBookModal lead={l} onClose={() => setBooking(false)}
        onBooked={(b) => { setBooking(false); setHmsPing((n) => n + 1); toast(`Booked in 1HMS for ${new Date(`${b.date}T00:00:00`).toLocaleDateString('en-IN', { weekday: 'short', day: 'numeric', month: 'short' })}. 1HMS sends the confirmation.`); void load(); onChanged(); }} />}
      {lostOpen && <LostModal onClose={() => setLostOpen(false)} onSave={(reason) => { setLostOpen(false); void patch({ status: 'lost', lostReason: reason }, 'Marked not interested.'); }} />}
      {qr && <QrPosterModal info={qr} onClose={() => setQr(null)} />}
    </div>
  );
}

const quick = () => {
  const dr = brandDoctor();
  if (dr) return [
    `नमस्ते! आप ${dr.name} (${dr.title}) की टीम से बात कर रहे हैं। बताइए, किस परेशानी के लिए दिखाना चाहते हैं?`,
    `Namaste! ${dr.name} (${dr.title}) ki team se baat kar rahe hain. Bataiye, kis pareshani ke liye dikhana chahte hain?`,
    `${dr.short} की OPD सुबह 9 बजे से दोपहर 2 बजे तक है। किस दिन आना ठीक रहेगा?`,
    `${dr.short} के साथ आपका appointment बुक हो गया है। आते समय पुरानी रिपोर्ट साथ लाएं।`,
    `Thank you! ${dr.short}'s team will call you shortly.`,
  ];
  return [
  `नमस्ते! हम ${orgName()} से बात कर रहे हैं। आप किस समस्या के लिए दिखाना चाहते हैं?`,
  'OPD सुबह 9 बजे से दोपहर 2 बजे तक है। किस दिन आना ठीक रहेगा?',
  'आपका appointment बुक हो गया है। आते समय पुरानी रिपोर्ट साथ लाएं।',
  'Thank you! Our desk will call you shortly.',
  ];
};

function dayLabelOf(iso: string) {
  const d = istDay(iso), today = istDay(new Date().toISOString()), y = istDay(new Date(Date.now() - 864e5).toISOString());
  return d === today ? tx("Today") : d === y ? tx("Yesterday") : new Intl.DateTimeFormat('en-IN', { weekday: 'long', day: 'numeric', month: 'long', timeZone: 'Asia/Kolkata' }).format(new Date(iso));
}

function WaBubble({ m }: { m: TimelineItem }) {
  useLang();
  const mine = m.kind === 'out';
  return (
    <div className={`ch-msg${mine ? ' is-mine' : ''}${m.status === 'failed' ? ' is-failed' : ''}`}>
      <div className="ch-bubble">
        {mine && <span className="ch-sender">{m.byName ?? tx("Auto-reply")}{m.msgType === 'template' ? tx(" · template") : ''}</span>}
        {!mine && m.media && <WaMedia m={{ id: m.id, type: m.msgType ?? '', text: m.text, media: m.media }} />}
        {!m.media && m.msgType && m.msgType !== 'text' && m.msgType !== 'template' && m.msgType !== 'button' && !mine && (
          <span className="ld-media"><FileText size={13} aria-hidden />{' '}{tx("They sent {a}. Open WhatsApp on the desk phone to see it.", { a: tx(m.msgType === 'image' ? tx("a photo") : m.msgType === 'audio' ? tx("a voice message") : m.msgType === 'document' ? tx("a document") : m.msgType === 'location' ? tx("a location") : 'something') })}</span>
        )}
        {!(m.media && PLACEHOLDERS.test(m.text)) && <span className="ch-text">{m.text}</span>}
        <span className="ch-meta">
          {timeFmt.format(new Date(m.at))}
          {mine && (m.status === 'failed' ? <span className="ch-fail" title={m.error ?? undefined}>{tx("Not delivered")}{m.error ? `: ${m.error}` : ''}</span>
            : m.status === 'read' ? <CheckCheck size={15} aria-label={tx("Read")} className="is-read" />
              : m.status === 'delivered' ? <CheckCheck size={15} aria-label={tx("Delivered")} /> : <Check size={14} aria-label={tx("Sent")} />)}
        </span>
      </div>
    </div>
  );
}

function ActivityLine({ a }: { a: TimelineItem }) {
  useLang();
  const isCall = a.kind === 'call', isNote = a.kind === 'note';
  if (isCall || isNote) {
    return (
      <div className={`ld-act-card${isCall ? ' is-call' : ''}`}>
        <span className="ld-act-ic" aria-hidden>{isCall ? <PhoneCall size={14} /> : <StickyNote size={14} />}</span>
        <span className="ld-act-text"><strong>{a.byName ?? tx("System")}{isCall ? tx(" · call") : ''}</strong> {a.text}</span>
        <span className="ld-act-time">{timeFmt.format(new Date(a.at))}</span>
      </div>
    );
  }
  return (
    <div className="ld-act">
      <span>{a.kind === 'created' ? <UserPlus size={12} aria-hidden /> : null}{a.text}{a.byName ? ` · ${a.byName}` : ''} · {timeFmt.format(new Date(a.at))}</span>
    </div>
  );
}

function LostModal({ onClose, onSave }: { onClose: () => void; onSave: (reason: string) => void }) {
  useLang();
  const [reason, setReason] = useState('');
  return (
    <Modal title={tx("Not interested")} onClose={onClose}
      actions={<>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx("Cancel")}</button>
        <button type="button" className="crm-btn" onClick={() => onSave(reason.trim())}>{tx("Save")}</button>
      </>}>
      <p className="crm-sub" style={{ margin: 0 }}>{tx("Why? It helps the team see what to fix. If they write again later, the lead opens again by itself.")}</p>
      <div className="crm-chips">
        {LOST_REASONS.map((r) => <button key={r} type="button" className="crm-chip" aria-pressed={reason === r} onClick={() => setReason(r)}>{tx(r)}</button>)}
      </div>
      <label className="crm-field">{tx("Or in your words")}
        <input className="crm-input" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={200} />
      </label>
    </Modal>
  );
}

interface PartnerHit { clientId: string; name: string; type: string; panchayat?: string | null }

function AddLead({ onClose, onAdded }: { onClose: () => void; onAdded: (id: string, existed: boolean) => void }) {
  useLang();
  const [name, setName] = useState('');
  const [phone, setPhone] = useState('');
  const [source, setSource] = useState('desk');
  const [sourceRef, setSourceRef] = useState('');
  const [dept, setDept] = useState('');
  const [adNames, setAdNames] = useState<string[] | null>(null);
  // Google Ads campaign names, so "Which ad?" matches the campaign exactly.
  useEffect(() => {
    if (source !== 'google_ads' || adNames) return;
    let live = true;
    crm.get<{ google: string[] }>('/api/v1/leads/ad-campaigns').then((r) => { if (live) setAdNames(r.google); }).catch(() => { if (live) setAdNames([]); });
    return () => { live = false; };
  }, [source, adNames]);
  const [note, setNote] = useState('');
  const [heard, setHeard] = useState<Heard>({ key: '', code: '', detail: '' });
  const [mine, setMine] = useState(true);
  const [partner, setPartner] = useState<PartnerHit | null>(null);
  const [pq, setPq] = useState('');
  const [hits, setHits] = useState<PartnerHit[]>([]);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    const s = pq.trim();
    if (s.length < 2) return;
    let alive = true;
    const t = setTimeout(() => {
      crm.get<{ rows: PartnerHit[] }>(`/api/v1/partners?tab=all&pageSize=6&q=${encodeURIComponent(s)}`).then((r) => { if (alive) setHits(r.rows); }).catch(() => alive && setHits([]));
    }, 250);
    return () => { alive = false; clearTimeout(t); };
  }, [pq]);
  const digits = phone.replace(/\D/g, '');
  const valid = name.trim().length > 0 && (digits.length === 10 || (digits.length === 12 && digits.startsWith('91')));
  const save = async () => {
    setBusy(true);
    setError(null);
    try {
      const r = await crm.post<{ id: string; existed: boolean }>('/api/v1/leads', {
        name: name.trim(), phone: digits, source, sourceRef: sourceRef.trim() || null, department: dept.trim() || null,
        note: note.trim() || null, partnerClientId: partner?.clientId ?? null, assignToMe: mine,
        heard: ASK_SOURCES.has(source) && heard.key ? heard.key : null, heardCode: heard.code.trim() || null, heardDetail: heard.detail.trim() || null,
      });
      onAdded(r.id, r.existed);
    } catch (e) { setError(friendlyError(e)); setBusy(false); }
  };
  return (
    <Modal title={tx("Add a lead")} onClose={onClose}
      actions={<>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx("Cancel")}</button>
        <button type="button" className="crm-btn" disabled={!valid || busy} onClick={() => void save()}>{busy ? tx("Adding…") : tx("Add lead")}</button>
      </>}>
      <div className="ld-form">
        <label className="crm-field">{tx("Name")}
          <input className="crm-input" value={name} onChange={(e) => setName(e.target.value)} maxLength={120} autoComplete="off" />
        </label>
        <label className="crm-field">{tx("Mobile number")}
          <input className="crm-input" value={phone} onChange={(e) => setPhone(e.target.value)} inputMode="tel" placeholder={tx("10 digits")} maxLength={16} />
        </label>
      </div>
      <div className="crm-field">How did they reach us?
        <div className="crm-chips">
          {SOURCES.filter((s) => s.key !== 'whatsapp' && s.key !== 'partner_qr').map((s) => (
            <button key={s.key} type="button" className="crm-chip" aria-pressed={source === s.key} onClick={() => setSource(s.key)}>{tx(s.label)}</button>
          ))}
        </div>
      </div>
      {ASK_SOURCES.has(source) && (
        <div className="crm-field">How did they hear about us? <span className="crm-sub">{tx("Ask them: it tells us which posters, reels and people bring patients.")}</span>
          <HeardPicker value={heard} onChange={setHeard} />
        </div>
      )}
      {(source === 'camp' || source === 'ad' || source === 'web' || source === 'google_ads') && (
        <label className="crm-field">{source === 'camp' ? 'Which camp?' : source === 'ad' || source === 'google_ads' ? 'Which ad?' : 'Which page or campaign?'}
          <input className="crm-input" value={sourceRef} onChange={(e) => setSourceRef(e.target.value)} maxLength={80} placeholder={source === 'camp' ? tx("e.g. Kasba, 12 Nov") : source === 'google_ads' ? tx("Pick the campaign") : ''}
            list={source === 'google_ads' ? 'ld-ad-campaigns' : undefined} />
          {source === 'google_ads' && (
            <>
              <datalist id="ld-ad-campaigns">{(adNames ?? []).map((n) => <option key={n} value={n} />)}</datalist>
              {adNames && adNames.length > 0 && (
                <span className="crm-chips" style={{ marginTop: 6 }}>
                  {adNames.slice(0, 6).map((n) => <button key={n} type="button" className="crm-chip" aria-pressed={sourceRef === n} onClick={() => setSourceRef(n)}>{n}</button>)}
                </span>
              )}
            </>
          )}
        </label>
      )}
      <div className="crm-field">Sent by a partner? (optional)
        {partner ? (
          <span className="ld-picked">{partner.name} <span className="crm-sub">{partner.panchayat}</span>
            <button type="button" onClick={() => setPartner(null)} aria-label={tx("Remove partner")}><X size={14} /></button></span>
        ) : (
          <>
            <input className="crm-input" value={pq} onChange={(e) => setPq(e.target.value)} placeholder={tx("Search ASHA, RMP, shop…")} />
            {pq.trim().length >= 2 && hits.length > 0 && (
              <ul className="ld-hits">
                {hits.map((h) => <li key={h.clientId}><button type="button" onClick={() => { setPartner(h); setPq(''); setHits([]); }}>{h.name} <span className="crm-sub">{[h.type, h.panchayat].filter(Boolean).join(' · ')}</span></button></li>)}
              </ul>
            )}
          </>
        )}
      </div>
      <div className="ld-form">
        <label className="crm-field">Department (optional)
          <input className="crm-input" value={dept} onChange={(e) => setDept(e.target.value)} maxLength={80} />
        </label>
        <label className="crm-field" style={{ flexDirection: 'row', alignItems: 'center', gap: 8, alignSelf: 'end', height: 44 }}>
          <input type="checkbox" checked={mine} onChange={(e) => setMine(e.target.checked)} />{" "}{tx("I'll handle it")}
        </label>
      </div>
      <label className="crm-field">What do they need?
        <textarea className="crm-textarea" rows={2} value={note} onChange={(e) => setNote(e.target.value)} maxLength={500} placeholder={tx("e.g. Knee pain for 2 months, wants to see the orthopaedic doctor")} />
      </label>
      {error && <div className="crm-error" role="alert">{error}</div>}
    </Modal>
  );
}

function CampQr({ onClose }: { onClose: () => void }) {
  useLang();
  const [camp, setCamp] = useState('');
  const [info, setInfo] = useState<QrPosterInfo | null>(null);
  const [error, setError] = useState<string | null>(null);
  const make = async () => {
    try {
      const r = await crm.get<{ message: string; waLink: string | null; displayPhone?: string | null }>(`/api/v1/leads/link${camp.trim() ? `?camp=${encodeURIComponent(camp.trim())}` : ''}`);
      setInfo({ title: camp.trim() || orgName(), sub: camp.trim() ? tx("Health camp") : undefined, waLink: r.waLink, message: r.message, displayPhone: r.displayPhone });
    } catch (e) { setError(friendlyError(e)); }
  };
  if (info) return <QrPosterModal info={info} onClose={onClose} intro={<p className="crm-sub" style={{ margin: 0 }}>{tx("Everyone who scans this lands in the leads inbox tagged with {a}.", { a: camp.trim() ? `“${camp.trim()}”` : tx('the poster') })}</p>} />;
  return (
    <Modal title={tx("QR code for a camp or poster")} onClose={onClose}
      actions={<>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>{tx("Cancel")}</button>
        <button type="button" className="crm-btn" onClick={() => void make()}>{tx("Make QR code")}</button>
      </>}>
      <p className="crm-sub" style={{ margin: 0 }}>{tx("People scan it and WhatsApp opens with a message to the {a} already typed. For a partner's own code, open the partner and choose “WhatsApp QR”.", { a: tx(place()) })}</p>
      <label className="crm-field">Camp or poster name (optional)
        <input className="crm-input" value={camp} onChange={(e) => setCamp(e.target.value)} maxLength={60} placeholder={tx("e.g. Kasba camp 12 Nov")} />
      </label>
      {error && <div className="crm-error" role="alert">{error}</div>}
    </Modal>
  );
}

/** "How did you hear about us?": the same keys as Attribution.Heard on the server. */
const HEARD: { key: string; label: string }[] = [
  { key: 'friend', label: 'Friend or family' }, { key: 'patient', label: 'An old patient' }, { key: 'doctor', label: 'A doctor' }, { key: 'partner', label: 'Partner or ASHA' },
  { key: 'camp', label: 'Health camp' }, { key: 'facebook', label: 'Facebook' }, { key: 'instagram', label: 'Instagram' }, { key: 'youtube', label: 'YouTube' },
  { key: 'whatsapp', label: 'WhatsApp' }, { key: 'google', label: 'Google search' }, { key: 'hoarding', label: 'Hoarding' }, { key: 'poster', label: 'Poster or pamphlet' },
  { key: 'newspaper', label: 'Newspaper or radio' }, { key: 'other', label: 'Something else' },
];
/** Answers that can carry a code: what's printed on a hoarding or poster, or said at the end of a reel. */
const HEARD_CODE = new Set(['hoarding', 'poster', 'facebook', 'instagram', 'youtube', 'newspaper']);
const ASK_SOURCES = new Set(['desk', 'walk_in', 'missed_call']);
interface Heard { key: string; code: string; detail: string }

function HeardPicker({ value, onChange }: { value: Heard; onChange: (h: Heard) => void }) {
  useLang();
  return (
    <>
      <div className="crm-chips" role="group" aria-label="How did they hear about us?">
        {HEARD.map((h) => (
          <button key={h.key} type="button" className="crm-chip" aria-pressed={value.key === h.key} onClick={() => onChange({ ...value, key: value.key === h.key ? '' : h.key })}>{tx(h.label)}</button>
        ))}
      </div>
      {value.key && (
        <div className="ld-form" style={{ marginTop: 8 }}>
          {HEARD_CODE.has(value.key) && (
            <label className="crm-field">Code they saw (optional)
              <input className="crm-input" value={value.code} onChange={(e) => onChange({ ...value, code: e.target.value.toUpperCase() })} maxLength={16} placeholder={tx("e.g. HRD-KASBA")} autoComplete="off" />
            </label>
          )}
          <label className="crm-field">{value.key === 'friend' || value.key === 'patient' || value.key === 'doctor' ? 'Who? (optional)' : 'Where? (optional)'}
            <input className="crm-input" value={value.detail} onChange={(e) => onChange({ ...value, detail: e.target.value })} maxLength={120}
              placeholder={value.key === 'hoarding' || value.key === 'poster' ? tx("e.g. Kasba bus stand") : value.key === 'doctor' ? tx("e.g. Dr. Alam, Araria") : ''} />
          </label>
        </div>
      )}
    </>
  );
}

/** In a phoned-in or walk-in lead: one tap to record where they heard of the hospital. */
function AskHeard({ id, onSaved }: { id: string; onSaved: (m: string) => void }) {
  useLang();
  const [h, setH] = useState<Heard>({ key: '', code: '', detail: '' });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const save = async () => {
    setBusy(true); setError(null);
    try {
      const r = await crm.post<{ linked: boolean }>(`/api/v1/leads/${id}/heard`, { heard: h.key, code: h.code.trim() || null, detail: h.detail.trim() || null });
      onSaved(r.linked ? tx("Saved, and matched to the code they saw") : tx("Saved"));
    } catch (e) { setError(friendlyError(e)); setBusy(false); }
  };
  return (
    <div className="ld-ask" role="group" aria-labelledby={`ld-ask-${id}`}>
      <strong id={`ld-ask-${id}`}>Ask them: how did you hear about us?</strong>
      <HeardPicker value={h} onChange={setH} />
      {h.key && <button type="button" className="crm-btn is-sm" style={{ alignSelf: 'flex-start' }} disabled={busy} onClick={() => void save()}>{busy ? tx("Saving…") : tx("Save answer")}</button>}
      {error && <div className="crm-error" role="alert">{error}</div>}
    </div>
  );
}

const TOUCH_KIND: Record<string, string> = { asked: 'Told the desk', post: 'Post', ref: 'Link', code: 'Code', ad: 'Ad', broadcast: 'Broadcast reply', story: 'Story', comment: 'Comment', page: 'Website page', partner: 'Partner', camp: 'Camp', desk: 'Told the desk', topic: 'Topic' };
const TOUCH_CHANNEL: Record<string, string> = { whatsapp: 'WhatsApp', instagram: 'Instagram', facebook: 'Facebook', web: 'Website', form: 'Form', call: 'Call', walk_in: 'Walk-in', camp: 'Camp', partner: 'Partner' };
function touchLabel(t: { channel: string; kind: string; content?: string | null; code?: string | null; broadcast?: string | null; ref?: string | null; detail?: string | null; heard?: string | null }) {
  const what = t.kind === 'asked'
    ? [t.heard ?? t.ref, t.content ? `${t.content}${t.code ? ` (${t.code})` : ''}` : null, t.detail].filter(Boolean).join(' · ')
    : t.content ? `${t.content}${t.code ? ` (${t.code})` : ''}` : t.broadcast ?? t.detail ?? t.ref ?? '';
  return `${tx(TOUCH_CHANNEL[t.channel] ?? t.channel)} · ${tx(TOUCH_KIND[t.kind] ?? t.kind)}${what ? `: ${what}` : ''}`;
}
