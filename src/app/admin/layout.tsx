'use client';

import MessagesDrawer, { openMessages } from '@/components/crm/MessagesDrawer';
import { NotificationBell, NotificationPopups, NOTIFY_EVENT } from '@/components/crm/NotificationBell';
import CallLayer from '@/components/crm/calls/CallLayer';
import type { LiveNotification } from '@/lib/crm/live';
import './crm.css';
import Image from 'next/image';
import Link from 'next/link';
import { usePathname, useRouter } from 'next/navigation';
import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore, type ComponentType } from 'react';
import {
  Sun, Users, MessageCircle, MapPin, Building2, Landmark, Network, ShieldCheck, LogOut, Menu, MoreHorizontal,
  PanelLeftClose, PanelLeftOpen, History, MessagesSquare, ChevronRight, UserPlus, Tent,
  AtSign, Search, KanbanSquare, IndianRupee, Globe, ChevronDown, Megaphone, TrendingUp, Settings2,
} from 'lucide-react';
import { LANGS, setLang, useT, type Lang } from '@/lib/i18n';
import { crm, logout as apiLogout, setSessionExpiredHandler } from '@/lib/sync/api-client';
import { useLiveEvents } from '@/lib/crm/live';
import { usePresenceBeat } from '@/lib/crm/presence';
import { useAgentStore } from '@/store/agent-store';
import { canView, clearAccess, isDashboardRole, orgName, ROLE_LABELS, useAccess, type PageKey } from '@/lib/crm/access';
import { initials } from '@/components/crm/ui';
import { CentreSwitcher } from '@/components/crm/chain/CentreSwitcher';

type IconType = ComponentType<{ size?: number; strokeWidth?: number; 'aria-hidden'?: boolean }>;

type Gate = PageKey | 'admin' | 'chat' | 'leads' | 'wa' | 'referrals' | 'everyone' | 'ai' | 'platform' | 'brand';

/** One tab of a menu item: a page of its own, so old links keep working. */
interface NavTab {
  href: string;
  label: string;
  page: Gate;
  /** extra paths that open this tab */
  match?: string[];
}

interface NavItem {
  label: string;
  icon: IconType;
  /** The item's pages, shown as a row of tabs; the first one the person may see opens from the menu. */
  tabs: NavTab[];
  phone?: boolean; // shown in the phone bottom bar when allowed
  /** which unread count shows on it */
  badge?: 'chat' | 'social' | 'leads';
}

/** A menu item as this person sees it: only the tabs they may open, and where the menu link goes. */
type ShownItem = NavItem & { href: string };

const one = (href: string, label: string, page: Gate, match?: string[]): NavTab[] => [{ href, label, page, match }];

/** The menu: 18 items. Pages that do one job together are tabs of one item. */
const NAV: { group: string; items: NavItem[] }[] = [
  {
    group: 'Overview',
    items: [
      { label: 'Today', icon: Sun, phone: true, tabs: [
        { href: '/admin/today', label: 'Today', page: 'everyone' },
        { href: '/admin/dashboard', label: 'Numbers', page: 'dashboard' },
      ] },
      { label: 'Improve', icon: TrendingUp, tabs: one('/admin/improve', 'Improve', 'ai') },
      { label: 'Team board', icon: KanbanSquare, tabs: one('/admin/work', 'Team board', 'work') },
      { label: 'Chat', icon: MessagesSquare, phone: true, badge: 'chat', tabs: one('/admin/chat', 'Chat', 'chat') },
    ],
  },
  {
    group: 'Patients',
    items: [
      { label: 'Leads', icon: UserPlus, phone: true, badge: 'leads', tabs: [
        { href: '/admin/leads', label: 'Inbox', page: 'leads' },
        { href: '/admin/followups', label: 'Follow-ups', page: 'leads' },
        { href: '/admin/feedback', label: 'Feedback', page: 'leads' },
        { href: '/admin/contacts', label: 'All contacts', page: 'leads' },
        { href: '/admin/lead-sources', label: 'Lead sources', page: 'leads' },
        { href: '/admin/hospital-data', label: 'Hospital data', page: 'hospital_data' },
      ] },
      { label: 'WhatsApp', icon: MessageCircle, tabs: one('/admin/whatsapp', 'WhatsApp', 'wa', ['/admin/broadcasts', '/admin/whatsapp-setup']) },
    ],
  },
  {
    group: 'Grow',
    items: [
      { label: 'Website', icon: Globe, tabs: [
        { href: '/admin/website', label: 'Pages', page: 'website' },
        { href: '/admin/seo', label: 'SEO', page: 'website' },
        { href: '/admin/keywords', label: 'Keywords', page: 'social' },
      ] },
      { label: 'Google', icon: Search, tabs: one('/admin/google', 'Google', 'social') },
      { label: 'Facebook & Instagram', icon: AtSign, badge: 'social', tabs: one('/admin/social', 'Facebook & Instagram', 'social') },
      { label: 'Brand Studio', icon: Megaphone, tabs: one('/admin/brand', 'Brand Studio', 'brand') },
    ],
  },
  {
    group: 'Money',
    items: [
      { label: 'Marketing spend', icon: IndianRupee, tabs: one('/admin/spend', 'Marketing spend', 'payments') },
    ],
  },
  {
    group: 'Network',
    items: [
      { label: 'Partners', icon: Users, phone: true, tabs: [
        { href: '/admin/calls', label: 'Daily calls', page: 'calls' },
        { href: '/admin/referrals', label: 'Referrals', page: 'referrals', match: ['/admin/hospital-crm', '/admin/desk'] },
        // The old Pipeline page is now part of Partners (/admin/pipeline redirects there), so it has no tab of its own.
        { href: '/admin/partners', label: 'Partners', page: 'partners', match: ['/admin/pipeline'] },
        { href: '/admin/duplicates', label: 'Duplicates', page: 'partners' },
      ] },
      { label: 'Camps', icon: Tent, tabs: [
        { href: '/admin/camps', label: 'Health camps', page: 'camps' },
        { href: '/admin/surveys', label: 'Surveys', page: 'analytics' },
        { href: '/admin/games', label: 'QR games', page: 'camps' },
      ] },
      { label: 'Field team', icon: MapPin, tabs: [
        { href: '/admin/map', label: 'Live map', page: 'field' },
        { href: '/admin/activity', label: 'Activity', page: 'field' },
        { href: '/admin/coverage', label: 'Coverage', page: 'field', match: ['/admin/panchayats'] },
        { href: '/admin/field-surveys', label: 'Field mapping', page: 'field' },
        { href: '/admin/assignments', label: 'Assignments', page: 'field' },
        { href: '/admin/leave', label: 'Attendance', page: 'field' },
        { href: '/admin/hoardings', label: 'Hoardings', page: 'hoardings' },
        { href: '/admin/agents', label: 'Agents', page: 'field' },
        { href: '/admin/app', label: 'App', page: 'everyone' },
      ] },
    ],
  },
  {
    group: 'Settings',
    items: [
      { label: 'Departments & doctors', icon: Building2, tabs: one('/admin/departments', 'Departments & doctors', 'departments') },
      { label: 'Users & roles', icon: ShieldCheck, tabs: one('/admin/users', 'Users & roles', 'users') },
      { label: 'Clinic settings', icon: Settings2, tabs: [
        { href: '/admin/setup', label: 'Set up', page: 'admin' },
        { href: '/admin/plan', label: 'Plan', page: 'admin' },
        { href: '/admin/security', label: 'Sign-in security', page: 'everyone' },
        { href: '/admin/software', label: 'Hospital software', page: 'admin' },
        { href: '/admin/data-protection', label: 'Data protection', page: 'admin' },
      ] },
      { label: 'Activity log', icon: History, tabs: [
        { href: '/admin/audit', label: 'Activity', page: 'admin' },
        { href: '/admin/sync', label: 'Sync health', page: 'admin' },
      ] },
      { label: 'All centres', icon: Network, tabs: [{ href: '/admin/chain', label: 'All centres', page: 'admin', match: ['/admin/chain/new'] }] },
      { label: 'Organisations', icon: Landmark, tabs: one('/admin/platform', 'Organisations', 'platform') },
    ],
  },
];

/** Pages kept, with their data, but out of the menu: open by their address only. */
const OFF_MENU: NavTab[] = [
  { href: '/admin/payments', label: 'Payments', page: 'payments' },
  { href: '/admin/reports', label: 'Analytics', page: 'analytics' },
];

// Desktop sidebar collapsed/expanded — remembered per browser.
const COLLAPSE_KEY = 'crm-sidebar-collapsed';
const collapseListeners = new Set<() => void>();
function readCollapsed(): boolean {
  try { return localStorage.getItem(COLLAPSE_KEY) === '1'; } catch { return false; }
}
function writeCollapsed(v: boolean) {
  try { localStorage.setItem(COLLAPSE_KEY, v ? '1' : '0'); } catch { /* storage blocked: still toggles for this visit */ }
  memCollapsed = v;
  collapseListeners.forEach((l) => l());
}
let memCollapsed: boolean | null = null;
function useSidebarCollapsed(): [boolean, (v: boolean) => void] {
  const value = useSyncExternalStore(
    (cb) => { collapseListeners.add(cb); return () => { collapseListeners.delete(cb); }; },
    () => memCollapsed ?? (memCollapsed = readCollapsed()),
    () => false,
  );
  return [value, writeCollapsed];
}

// Which menu sections are open — remembered per browser. The section of the page you are on is always open.
const OPEN_KEY = 'crm-nav-open';
function readOpen(): string[] | null {
  try { const v = localStorage.getItem(OPEN_KEY); return v ? (JSON.parse(v) as string[]) : null; } catch { return null; }
}
function useOpenGroups(): [Set<string> | null, (g: string, open: boolean) => void] {
  const [open, setOpen] = useState<Set<string> | null>(null);
  useEffect(() => { const t = setTimeout(() => setOpen(new Set(readOpen() ?? ['Overview'])), 0); return () => clearTimeout(t); }, []);
  const set = useCallback((g: string, o: boolean) => {
    setOpen((cur) => {
      const n = new Set(cur ?? ['Overview']);
      if (o) n.add(g); else n.delete(g);
      try { localStorage.setItem(OPEN_KEY, JSON.stringify([...n])); } catch { /* storage blocked: still works for this visit */ }
      return n;
    });
  }, []);
  return [open, set];
}

function tabActive(pathname: string, tab: NavTab): boolean {
  // /admin/sync/dlq still opens Sync health; /admin/pipeline must not swallow /admin/referrals.
  if (pathname === tab.href || pathname.startsWith(tab.href + '/')) return true;
  return (tab.match ?? []).some((m) => pathname.startsWith(m));
}

export default function AdminLayout({ children }: { children: React.ReactNode }) {
  const pathname = usePathname() ?? '';
  const { t } = useT();
  const router = useRouter();
  const [moreOpen, setMoreOpen] = useState(false);
  const [collapsed, setCollapsed] = useSidebarCollapsed(); // desktop
  const [openGroups, setGroupOpen] = useOpenGroups();
  const [railOpen, setRailOpen] = useState(false); // tablet: rail expanded over the page

  const agentId = useAgentStore((s) => s.agentId);
  const name = useAgentStore((s) => s.name);
  const role = useAgentStore((s) => s.role);
  const hasHydrated = useAgentStore((s) => s.hasHydrated);
  const clearAuth = useAgentStore((s) => s.clearAuth);
  const { access, error: accessError } = useAccess();
  // Online / last seen in chat: a heartbeat while this tab is open.
  usePresenceBeat(hasHydrated && !!agentId);

  const handleLogout = () => {
    void apiLogout().catch(() => {});
    clearAccess();
    clearAuth();
    router.push('/login');
  };

  useEffect(() => {
    setSessionExpiredHandler(() => {
      clearAccess();
      clearAuth();
      router.replace('/login');
    });
    return () => setSessionExpiredHandler(null);
  }, [clearAuth, router]);

  useEffect(() => {
    if (!hasHydrated) return;
    if (!agentId) {
      router.replace('/login');
      return;
    }
    // Field agents work only in the agent app — never the dashboard.
    if (role && !isDashboardRole(role)) router.replace('/home');
  }, [hasHydrated, agentId, role, router]);

  // Close the phone "More" sheet on navigation.
  const [lastPath, setLastPath] = useState(pathname);
  if (lastPath !== pathname) {
    setLastPath(pathname);
    setMoreOpen(false);
    setRailOpen(false);
  }

  useEffect(() => {
    if (!railOpen) return;
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') setRailOpen(false); };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [railOpen]);

  // One button: on desktop it collapses/expands; on tablet it opens/closes the rail panel.
  const toggleSidebar = () => {
    if (window.matchMedia('(min-width: 1200px)').matches) setCollapsed(!collapsed);
    else setRailOpen((o) => !o);
  };

  // Chat: everyone who signs in to the CRM (Team and one-to-one chats; the office chats need field access, decided by the API).
  // Team board: office roles by default; an admin can change it in Users & roles.
  // Improve: admins and marketing managers (same rule as the API).
  const allowed = useCallback((page: Gate) => (page === 'everyone' ? !!access : page === 'platform' ? !!access?.isPlatformOwner : page === 'admin' ? !!access?.isAdmin
    : page === 'ai' ? !!access && (access.isAdmin || access.role === 'MarketingManager')
    : page === 'chat' ? !!access
      // Leads: whoever works the Referral desk or WhatsApp (same rule as the API).
      : page === 'leads' || page === 'wa' ? canView(access, 'desk') || canView(access, 'whatsapp')
        // Referrals: the front desk and the pipeline are one board now.
        : page === 'referrals' ? canView(access, 'desk') || canView(access, 'pipeline')
          // Brand Studio: whoever works on social posts, and whoever approves medical content (the doctor).
          : page === 'brand' ? canView(access, 'social') || (access?.pages?.website_review ?? 0) >= 2
          : canView(access, page)), [access]);

  const groups = useMemo(() => NAV.map((g) => ({
    group: g.group,
    items: g.items.flatMap((i): ShownItem[] => {
      const tabs = i.tabs.filter((tab) => allowed(tab.page));
      return tabs.length ? [{ ...i, tabs, href: tabs[0].href }] : [];
    }),
  })).filter((g) => g.items.length > 0), [allowed]);

  const allowedItems = groups.flatMap((g) => g.items);

  // Unread chat messages, for the badge on Chat.
  // Same rule as the Chat item in the menu: anyone who can open the chat page.
  const chatAllowed = !!access;
  const [chatUnread, setChatUnread] = useState(0);
  const refreshUnread = useCallback(() => {
    if (!chatAllowed) return;
    crm.get<{ total: number }>('/api/v1/chat/unread').then((r) => setChatUnread(r.total)).catch(() => undefined);
  }, [chatAllowed]);
  useEffect(() => {
    const first = setTimeout(refreshUnread, 0);
    const t = setInterval(() => { if (!document.hidden) refreshUnread(); }, 30000);
    return () => { clearTimeout(first); clearInterval(t); };
  }, [refreshUnread, pathname]);
  // New leads and unread WhatsApp messages, for the badge on Leads inbox.
  const leadsAllowed = canView(access, 'desk') || canView(access, 'whatsapp');
  const [leadsUnread, setLeadsUnread] = useState(0);
  const refreshLeads = useCallback(() => {
    if (!leadsAllowed) return;
    crm.get<{ unread: number; counts: Record<string, number> }>('/api/v1/leads?status=new&pageSize=1')
      .then((r) => setLeadsUnread(Math.max(r.unread, r.counts.new ?? 0))).catch(() => undefined);
  }, [leadsAllowed]);
  useEffect(() => {
    const first = setTimeout(refreshLeads, 0);
    const t = setInterval(() => { if (!document.hidden) refreshLeads(); }, 45000);
    return () => { clearTimeout(first); clearInterval(t); };
  }, [refreshLeads, pathname]);
  // Unread Facebook and Instagram messages, for the badge on Facebook & Instagram.
  const socialAllowed = canView(access, 'social');
  const [socialUnread, setSocialUnread] = useState(0);
  const refreshSocial = useCallback(() => {
    if (!socialAllowed) return;
    crm.get<{ unread: number }>('/api/v1/social/status').then((r) => setSocialUnread(r.unread)).catch(() => undefined);
  }, [socialAllowed]);
  useEffect(() => {
    const first = setTimeout(refreshSocial, 0);
    const t = setInterval(() => { if (!document.hidden) refreshSocial(); }, 60000);
    return () => { clearTimeout(first); clearInterval(t); };
  }, [refreshSocial, pathname]);
  const noop = useCallback(() => {}, []);
  // My notifications arrive on the same socket; the bell (and any page) listens for them on window.
  const onNotify = useCallback((n: LiveNotification) => {
    window.dispatchEvent(new CustomEvent(NOTIFY_EVENT, { detail: n }));
    if (n.kind === 'chat' || n.kind === 'team_chat') refreshUnread();
    if (n.kind === 'lead') { refreshLeads(); refreshSocial(); }
  }, [refreshUnread, refreshLeads, refreshSocial]);
  // Chat pings come in bursts (a message, then each reader's receipt): count once they settle.
  const unreadTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const onChatPing = useCallback(() => {
    if (unreadTimer.current) clearTimeout(unreadTimer.current);
    unreadTimer.current = setTimeout(() => { unreadTimer.current = null; refreshUnread(); }, 1500);
  }, [refreshUnread]);
  useEffect(() => () => { if (unreadTimer.current) clearTimeout(unreadTimer.current); }, []);
  useLiveEvents(noop, undefined, onChatPing, onNotify);
  const current = allowedItems.find((i) => i.tabs.some((tab) => tabActive(pathname, tab)));
  const currentTab = current?.tabs.find((tab) => tabActive(pathname, tab));
  const offMenu = OFF_MENU.find((tab) => tabActive(pathname, tab));
  const badgeOf = (i: ShownItem) => (i.badge === 'chat' ? chatUnread : i.badge === 'social' ? socialUnread : i.badge === 'leads' ? leadsUnread : 0);
  const phoneItems = allowedItems.filter((i) => i.phone).slice(0, 4);
  const moreItems = allowedItems.filter((i) => !phoneItems.includes(i));

  // Opening a page this role can't see → send them to the first page they can.
  const hereTab = [...NAV.flatMap((g) => g.items.flatMap((i) => i.tabs)), ...OFF_MENU].find((tab) => tabActive(pathname, tab));
  const blocked = !!access && !!hereTab && !allowed(hereTab.page) && allowedItems.length > 0;
  useEffect(() => {
    if (blocked) router.replace(allowedItems[0].href);
  }, [blocked, allowedItems, router]);

  const roleLabel = ROLE_LABELS[access?.role ?? ''] ?? access?.role ?? '';

  if (!hasHydrated || (!access && !accessError)) {
    return (
      <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'center', minHeight: '100dvh', background: '#f5f6f9' }}>
        <div style={{ width: 32, height: 32, border: '3px solid #e3e6ee', borderTopColor: '#0a72d6', borderRadius: '50%', animation: 'spin 0.8s linear infinite' }} aria-label="Loading" />
      </div>
    );
  }

  if (accessError && !access) {
    return (
      <div className="crm" style={{ alignItems: 'center', justifyContent: 'center', padding: 24 }}>
        <div className="crm-card" style={{ maxWidth: 420, display: 'flex', flexDirection: 'column', gap: 12 }}>
          <h1 className="crm-h2">Can&apos;t open the dashboard</h1>
          <p className="crm-sub">We couldn&apos;t check your access. Check your connection and try again.</p>
          <div style={{ display: 'flex', gap: 10 }}>
            <button type="button" className="crm-btn" onClick={() => window.location.reload()}>Try again</button>
            <button type="button" className="crm-btn is-secondary" onClick={handleLogout}>Sign out</button>
          </div>
        </div>
      </div>
    );
  }

  return (
    <div className="crm">
      {railOpen && <div className="crm-side-backdrop" onClick={() => setRailOpen(false)} />}
      <nav className={`crm-side${collapsed ? ' is-collapsed' : ''}${railOpen ? ' is-open' : ''}`} aria-label="Main">
        <div className="crm-brand">
          <Image src="/brand/nexeagle-mark.png" alt="" width={40} height={40} className="crm-brand-mark" priority unoptimized />
          <div className="crm-brand-text">
            <span className="crm-brand-name">NexEagle</span>
            <span className="crm-brand-sub">{orgName('full')}</span>
          </div>
          <button type="button" className="crm-icon-btn crm-collapse-btn" onClick={toggleSidebar}
            aria-label="Collapse or expand sidebar" title="Collapse or expand sidebar">
            <span className="crm-collapse-when-open"><PanelLeftClose size={18} aria-hidden /></span>
            <span className="crm-collapse-when-rail"><PanelLeftOpen size={18} aria-hidden /></span>
          </button>
        </div>

        <div className="crm-nav-scroll">
        {groups.map((g) => {
          const here = g.items.includes(current as never);
          const isOpen = here || (openGroups ? openGroups.has(g.group) : g.group === 'Overview');
          const waiting = g.items.reduce((n, i) => n + badgeOf(i), 0);
          const id = `nav-${g.group.replace(/\W+/g, '-').toLowerCase()}`;
          return (
            <div className={`crm-nav-group${isOpen ? '' : ' is-shut'}${here ? ' is-here' : ''}`} key={g.group}>
              <button type="button" className="crm-nav-head" aria-expanded={isOpen} aria-controls={id}
                onClick={() => { if (!here) setGroupOpen(g.group, !isOpen); }} title={here ? 'The page you are on is in this section' : undefined}>
                <span className="crm-nav-label">{t(g.group)}</span>
                {!isOpen && waiting > 0 && <span className="crm-nav-badge is-lead" aria-label={`${waiting} waiting`}>{waiting > 99 ? '99+' : waiting}</span>}
                {!isOpen && <span className="crm-nav-count" aria-hidden>{g.items.length}</span>}
                <ChevronDown size={15} className="crm-nav-chev" aria-hidden />
              </button>
              <div className="crm-nav-items" id={id}>
              {g.items.map((item) => {
                const Icon = item.icon;
                const active = current === item;
                return (
                  <Link key={item.href} href={item.href} className="crm-nav-item" aria-current={active ? 'page' : undefined} title={t(item.label)}>
                    <Icon size={18} strokeWidth={2} aria-hidden />
                    <span className="crm-nav-text">{t(item.label)}</span>
                    {badgeOf(item) > 0 && <span className={`crm-nav-badge${item.badge === 'chat' ? '' : ' is-lead'}`} aria-label={`${badgeOf(item)} ${item.badge === 'leads' ? 'new' : 'unread'}`}>{badgeOf(item) > 99 ? '99+' : badgeOf(item)}</span>}
                  </Link>
                );
              })}
              </div>
            </div>
          );
        })}
        </div>

        <div className="crm-user">
          <div className="crm-avatar" aria-hidden="true">{initials(name)}</div>
          <div className="crm-user-text">
            <span className="crm-user-name">{name ?? agentId}</span>
            <span className="crm-user-role">{roleLabel}</span>
          </div>
          <button type="button" className="crm-icon-btn" onClick={handleLogout} aria-label="Sign out" title="Sign out">
            <LogOut size={18} aria-hidden />
          </button>
        </div>
      </nav>

      <div className="crm-main">
        {/* Desktop top bar: where you are, messages, notifications, you. */}
        <header className="crm-topnav">
          <CentreSwitcher />
          <nav className="crm-crumbs" aria-label="Breadcrumb">
            <span>{t(groups.find((g) => g.items.includes(current as never))?.group ?? 'NexEagle')}</span>
            <ChevronRight size={14} aria-hidden />
            <strong>{t(current?.label ?? offMenu?.label ?? 'Today')}</strong>
            {current && currentTab && current.tabs.length > 1 && currentTab.label !== current.label && <><ChevronRight size={14} aria-hidden /><span>{t(currentTab.label)}</span></>}
          </nav>
          <span style={{ flex: 1 }} />
          {chatAllowed && (
            <button type="button" className="crm-top-icon" onClick={() => openMessages()} aria-label={chatUnread ? `Messages, ${chatUnread} unread` : 'Messages'} title="Messages">
              <MessagesSquare size={19} aria-hidden />
              {chatUnread > 0 && <span className="nt-count">{chatUnread > 99 ? '99+' : chatUnread}</span>}
            </button>
          )}
          <LangSwitch />
          <NotificationBell placement="nav" />
          <span className="crm-top-user" title={`${name ?? agentId} · ${roleLabel}`}>
            <span className="crm-avatar" aria-hidden="true">{initials(name)}</span>
            <span className="crm-top-user-text"><strong>{name ?? agentId}</strong><small>{roleLabel}</small></span>
          </span>
        </header>

        <div className="crm-topbar">
          <Image src="/brand/nexeagle-mark.png" alt="NexEagle" width={34} height={34} className="crm-brand-mark" style={{ width: 34, height: 34 }} priority unoptimized />
          <div style={{ display: 'flex', flexDirection: 'column', minWidth: 0 }}>
            <span style={{ fontSize: 12, color: '#aeb7ca', whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>NexEagle · {orgName()}</span>
            <span style={{ fontFamily: 'Plus Jakarta Sans, sans-serif', fontWeight: 700, fontSize: 16 }}>{t(current?.label ?? offMenu?.label ?? 'Today')}</span>
          </div>
          <span style={{ marginLeft: 'auto', display: 'flex', gap: 6, alignItems: 'center' }} className="crm-top-bell">
            <CentreSwitcher compact />
            <NotificationBell placement="inline" />
          </span>
          <button type="button" className="crm-icon-btn" onClick={handleLogout} aria-label="Sign out">
            <LogOut size={18} aria-hidden />
          </button>
        </div>

        {current && current.tabs.length > 1 && (
          <div className="crm-section">
            <nav className="crm-tabs crm-section-tabs" aria-label={current.label}>
              {current.tabs.map((tab) => (
                <Link key={tab.href} href={tab.href} className="crm-tab" aria-current={tab === currentTab ? 'page' : undefined}>{t(tab.label)}</Link>
              ))}
            </nav>
          </div>
        )}
        {children}
      </div>

      <MessagesDrawer />
      <NotificationPopups />
      <CallLayer />

      <nav className="crm-bottom" aria-label="Main">
        {phoneItems.map((item) => {
          const Icon = item.icon;
          return (
            <Link key={item.href} href={item.href} aria-current={current === item ? 'page' : undefined}>
              <Icon size={22} aria-hidden />
              {t(item.label)}
            </Link>
          );
        })}
        {moreItems.length > 0 && (
          <button type="button" onClick={() => setMoreOpen(true)} aria-expanded={moreOpen} aria-current={current && moreItems.includes(current) ? 'page' : undefined}>
            <MoreHorizontal size={22} aria-hidden />
            More
          </button>
        )}
      </nav>

      {moreOpen && (
        <>
          <div className="crm-backdrop" onClick={() => setMoreOpen(false)} />
          <nav className="crm-more-sheet" aria-label="More pages">
            {moreItems.map((item) => {
              const Icon = item.icon;
              return (
                <Link key={item.href} href={item.href} aria-current={current === item ? 'page' : undefined}>
                  <Icon size={22} aria-hidden />
                  {t(item.label)}
                </Link>
              );
            })}
            <button type="button" className="crm-btn is-secondary" style={{ gridColumn: '1 / -1', marginTop: 8 }} onClick={() => setMoreOpen(false)}>
              <Menu size={16} aria-hidden /> Close
            </button>
          </nav>
        </>
      )}
    </div>
  );
}

/** English, Hindi or Bengali, for this person: kept on this browser and with their account. */
function LangSwitch() {
  const { lang, t } = useT();
  const pick = (l: Lang) => { setLang(l); void crm.put('/api/v1/me/language', { language: l }).catch(() => undefined); };
  return (
    <label className="crm-lang" title={t('Language')}>
      <span className="crm-sr">{t('Language')}</span>
      <select value={lang} onChange={(e) => pick(e.target.value as Lang)}>
        {LANGS.map((l) => <option key={l.key} value={l.key}>{l.label}</option>)}
      </select>
    </label>
  );
}
