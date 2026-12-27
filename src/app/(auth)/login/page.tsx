'use client';

import { isDashboardRole, rememberPlace } from '@/lib/crm/access';
import { useEffect, useRef, useState, useSyncExternalStore } from 'react';
import { useRouter } from 'next/navigation';
import Link from 'next/link';
import { loginWithPassword, syncPull, SIGNED_OUT_KEY, getOrg, setOrg, findOrg } from '@/lib/sync/api-client';
import { setSyncStateValue, isLocalDatabaseEmpty, getOrCreateDeviceId, db } from '@/lib/db';
import { refreshReferenceData } from '@/lib/sync/seeder';
import { useAgentStore } from '@/store/agent-store';
import type { LocalContact, LocalVisit, LocalShift, LocalReferral, LocalPanchayat } from '@/lib/db/schema';
import PwaInstallPrompt from '@/components/PwaInstallPrompt';
import NexMarketLogo from '@/components/NexMarketLogo';
import { LANGS, setLang, t, useLang } from '@/lib/i18n';

// Why the last session on this browser ended (a newer sign-in on another device of the same kind, etc.).
const outListeners = new Set<() => void>();
function readSignedOut(): string {
  try { return sessionStorage.getItem(SIGNED_OUT_KEY) ?? ''; } catch { return ''; }
}
function clearSignedOut() {
  try { sessionStorage.removeItem(SIGNED_OUT_KEY); } catch { /* storage off */ }
  outListeners.forEach((l) => l());
}

const LAST_USER_KEY = 'nx.lastUserId';
/** A page to return to after signing in (set by /connect/claude). */
const NEXT_KEY = 'nx.next';

/** The server's reason, without the request details ("API /api/v1/auth/login → 401: {…}"). */
function loginError(err: unknown): { message: string; lockedUntil?: number } {
  const raw = err instanceof Error ? err.message : '';
  const m = raw.match(/→ (\d{3}): ([\s\S]*)$/);
  if (!m) return { message: /fetch|network/i.test(raw) ? 'Can’t reach the server. Check your internet connection and try again.' : 'Something went wrong. Please try again.' };
  const status = Number(m[1]);
  let body: { message?: string; lockedUntil?: string } | string = m[2];
  try { body = JSON.parse(m[2]); } catch { /* plain text */ }
  const text = typeof body === 'string' ? body.replace(/^"|"$/g, '') : body.message ?? '';
  if (status === 423 && typeof body === 'object' && body.lockedUntil) return { message: text, lockedUntil: new Date(body.lockedUntil).getTime() };
  if (status === 404) return { message: text || 'We don’t know this organisation. Check the name and try again.' };
  if (status === 429) return { message: 'Too many sign-in attempts from this network. Wait a minute and try again.' };
  if (status === 401 || status === 400) return { message: text || 'Wrong User ID or password.' };
  return { message: text || 'Something went wrong. Please try again.' };
}

export default function LoginPage() {
  const signedOutReason = useSyncExternalStore(
    (cb) => { outListeners.add(cb); return () => { outListeners.delete(cb); }; },
    readSignedOut,
    () => '',
  );
  const router = useRouter();
  const setAuth = useAgentStore((s) => s.setAuth);

  const [userId, setUserId] = useState('');
  // The organisation's short sign-in name. Empty = the first organisation on this server.
  const [org, setOrgName] = useState('');
  const [orgFound, setOrgFound] = useState<{ key: string; name: string } | null | undefined>(undefined);
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState('');
  const [isLoading, setIsLoading] = useState(false);
  const [isInitializing, setIsInitializing] = useState(false);
  const [capsLock, setCapsLock] = useState(false);
  const [remember, setRemember] = useState(true);
  const [lockedUntil, setLockedUntil] = useState<number | null>(null);
  // The second step: the password was right, now the 6-digit code from the authenticator app.
  const [codeStep, setCodeStep] = useState(false);
  const [code, setCode] = useState('');
  const [trustDevice, setTrustDevice] = useState(true);
  const [useBackup, setUseBackup] = useState(false);
  const [now, setNow] = useState(() => Date.now());
  // The organisation is shown as a confirmed name once known; "Change" opens the box again.
  const [editOrg, setEditOrg] = useState(false);
  const [orgSaved, setOrgSaved] = useState(false);
  const lang = useLang();

  // The User ID used last time on this browser (never the password).
  useEffect(() => {
    let saved = '';
    try { saved = localStorage.getItem(LAST_USER_KEY) ?? ''; } catch { /* storage off */ }
    if (saved) {
      const t = setTimeout(() => { setUserId((u) => u || saved); document.getElementById('password-input')?.focus(); }, 0);
      return () => clearTimeout(t);
    }
  }, []);
  // The organisation used last time on this browser, or the one in the link (/login?org=…).
  useEffect(() => {
    let fromLink = '';
    try { fromLink = new URLSearchParams(window.location.search).get('org') ?? ''; } catch { /* no address */ }
    const start = (fromLink || getOrg()).trim().toLowerCase();
    if (!start) return;
    const t = setTimeout(() => { setOrgName((o) => o || start); setOrgSaved(true); }, 0);
    return () => clearTimeout(t);
  }, []);
  // Show the organisation's full name once a short name is typed, so a typo is seen before the password is sent.
  useEffect(() => {
    const k = org.trim().toLowerCase();
    let live = true;
    const t = setTimeout(() => {
      if (k.length < 3) { setOrgFound(undefined); return; }
      findOrg(k).then((o) => { if (live) setOrgFound(o); });
    }, 400);
    return () => { live = false; clearTimeout(t); };
  }, [org]);
  // Count down a sign-in lock.
  useEffect(() => {
    if (!lockedUntil) return;
    const t = setInterval(() => { const n = Date.now(); setNow(n); if (n >= lockedUntil) setLockedUntil(null); }, 1000);
    return () => clearInterval(t);
  }, [lockedUntil]);
  const lockLeft = lockedUntil ? Math.max(0, Math.ceil((lockedUntil - now) / 1000)) : 0;

  async function performLogin(targetId: string, targetPass: string) {
    setError('');
    clearSignedOut();
    setIsLoading(true);
    setIsInitializing(true);

    try {
      // Field work saved on this browser belongs to the organisation that was signed in here. Never mix two.
      const wanted = org.trim().toLowerCase();
      if (wanted !== getOrg() && !(await isLocalDatabaseEmpty())) {
        setError('This browser still holds field work from another organisation. Sign in to that one and let it sync, or use a different browser for this organisation.');
        setIsInitializing(false);
        return;
      }
      setOrg(wanted);
      const deviceId = await getOrCreateDeviceId();
      const auth = await loginWithPassword(targetId, targetPass, deviceId, codeStep ? code : undefined, trustDevice);
      if (auth.mfaRequired) {
        setCodeStep(true);
        setIsInitializing(false);
        setTimeout(() => document.getElementById('code-input')?.focus(), 0);
        return;
      }
      if (auth.language === 'hi' || auth.language === 'bn' || auth.language === 'en') setLang(auth.language);
      try { if (remember) localStorage.setItem(LAST_USER_KEY, targetId); else localStorage.removeItem(LAST_USER_KEY); } catch { /* storage off */ }

      // Persist to Dexie syncState for sync engine — no token here, the JWT
      // and refresh token are httpOnly cookies now, invisible to this code.
      await setSyncStateValue('agentId', auth.agentId);
      await setSyncStateValue('deviceId', auth.deviceId);

      // Persist to Zustand
      setAuth({
        agentId: auth.agentId,
        deviceId: auth.deviceId,
        name: auth.name,
        role: auth.role,
        profileCompleted: auth.profileCompleted,
      });

      // Refresh panchayats + questionnaire unconditionally (not just when
      // empty) — every login is a chance to pick up admin-side changes that
      // a previously-onboarded device would otherwise never see again.
      await refreshReferenceData();

      // Reinstall recovery: if local DB is empty, pull down all agent data
      const isEmpty = await isLocalDatabaseEmpty();
      if (isEmpty) {
        try {
          let hasMore = true;
          let page = 1;
          const pageSize = 500;
          
          while (hasMore) {
            const pulled = await syncPull({
              agentId: auth.agentId,
              deviceId: auth.deviceId,
              since: '1970-01-01T00:00:00Z',
              page,
              pageSize
            });

            if (pulled.panchayats?.length) {
              await db.panchayats.bulkPut(pulled.panchayats as LocalPanchayat[]);
            }
            if (pulled.contacts?.length) {
              await db.contacts.bulkPut(
                (pulled.contacts as LocalContact[]).map((c) => ({ ...c, syncedAt: new Date().toISOString() }))
              );
            }
            if (pulled.visits?.length) {
              await db.visits.bulkPut(
                (pulled.visits as LocalVisit[]).map((v) => ({ ...v, syncedAt: new Date().toISOString() }))
              );
            }
            if (pulled.shifts?.length) {
              await db.shifts.bulkPut(
                (pulled.shifts as LocalShift[]).map((s) => ({ ...s, syncedAt: new Date().toISOString() }))
              );
            }
            if (pulled.referrals?.length) {
              await db.referrals.bulkPut(
                (pulled.referrals as LocalReferral[]).map((r) => ({ ...r, syncedAt: new Date().toISOString() }))
              );
            }
            if (pulled.surveys?.length) {
              await db.surveyResponses.bulkPut(
                (pulled.surveys as import('@/lib/db/schema').LocalSurveyResponse[]).map((s) => ({ ...s, syncedAt: new Date().toISOString() }))
              );
            }
            if (pulled.surveyQuestions?.length) {
              await db.transaction('rw', db.surveyQuestions, async () => {
                await db.surveyQuestions.clear();
                await db.surveyQuestions.bulkPut(pulled.surveyQuestions!);
              });
            }

            hasMore = pulled.hasMore;
            page++;
          }
        } catch (pullErr) {
          console.warn('Reinstall recovery pull failed — continuing with an empty local DB:', pullErr);
        }
      }

      rememberPlace(auth.orgPlace);   // the organisation's own wording, right from the first screen

      // Sent here from another page that needs a sign-in (for now only Claude's Allow page): go back to it.
      let next = '';
      try { next = sessionStorage.getItem(NEXT_KEY) ?? ''; sessionStorage.removeItem(NEXT_KEY); } catch { /* storage off */ }
      // Also from the address (/login?next=claude), in case this tab lost its storage.
      try { if (!next && new URLSearchParams(window.location.search).get('next') === 'claude') next = '/connect/claude'; } catch { /* no address */ }
      if (auth.mustChangePassword) {
        router.push('/change-password');
      } else if (auth.mfaSetupRequired) {
        router.push('/admin/security?setup=1');
      } else if (next.startsWith('/connect/')) {
        router.push(next);
      } else if (isDashboardRole(auth.role)) {
        router.push('/admin/dashboard');
      } else {
        router.push('/home');
      }
    } catch (err: unknown) {
      const { message, lockedUntil: until } = loginError(err);
      setError(message);
      if (until) { setLockedUntil(until); setNow(Date.now()); }
      setIsInitializing(false);
    } finally {
      setIsLoading(false);
    }
  }

  async function handleFormSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (lockLeft > 0) return;
    if (!userId.trim() || !password) {
      setError('Enter your User ID and password.');
      return;
    }
    await performLogin(userId.trim(), password);
  }
  const caps = (e: React.KeyboardEvent<HTMLInputElement>) => setCapsLock(e.getModifierState?.('CapsLock') ?? false);
  const mmss = `${Math.floor(lockLeft / 60)}:${String(lockLeft % 60).padStart(2, '0')}`;

  return (
    <div className="ln-shell">
      <aside className="ln-side" aria-label="About NexMarket">
        <div className="ln-brand">
          <span className="ln-mark"><NexMarketLogo size={30} /></span>
          <span className="ln-name">NexMarket</span>
          <span className="ln-by">by NexEagle</span>
        </div>
        <div className="ln-pitch">
          <h1>{t('Every enquiry, partner and patient,')} <span>{t('in one place.')}</span></h1>
          <p>{t('Marketing for hospitals, clinics, diagnostic centres and labs.')}</p>
        </div>
        <ul className="ln-points">
          {POINTS.map((pt) => (
            <li key={pt.title}>
              <span className="ln-ico" aria-hidden="true">{pt.icon}</span>
              <span><strong>{t(pt.title)}</strong><span>{t(pt.line)}</span></span>
            </li>
          ))}
        </ul>
        <p className="ln-side-foot">{t('Made in India for healthcare teams')} · NexEagle</p>
      </aside>

      <main className="ln-main">
        <div className="ln-top">
          <span className="ln-top-brand"><NexMarketLogo size={28} /><span>NexMarket</span></span>
          <div className="ln-langs" role="group" aria-label="Language">
            {LANGS.map((l) => (
              <button key={l.key} type="button" aria-pressed={lang === l.key} onClick={() => setLang(l.key)} lang={l.key}>{l.label}</button>
            ))}
          </div>
        </div>
        <p className="ln-mob-pitch">{t('Every enquiry, partner and patient,')} <span>{t('in one place.')}</span></p>

        <div className="ln-center">
          <div className="ln-card">
            <PwaInstallPrompt />
            {isInitializing ? (
              <div className="lg-busy" role="status">
                <span className="lg-spinner spin" aria-hidden="true" />
                <strong>{t('Signing you in…')}</strong>
                <span>{t('Getting your data ready.')}</span>
              </div>
            ) : codeStep ? (
              <form onSubmit={(e) => { e.preventDefault(); if (code.trim() && lockLeft === 0) void performLogin(userId.trim(), password); }} className="ln-form" noValidate>
                <button type="button" className="ln-back" onClick={() => { setCodeStep(false); setCode(''); setError(''); }}>
                  <svg width={20} height={20} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="m15 18-6-6 6-6" /></svg>{t('Back')}
                </button>
                <span className="ln-shield" aria-hidden="true"><svg width={24} height={24} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10Z" /></svg></span>
                <div className="ln-title">
                  <h2>{useBackup ? t('Type one of your backup codes') : t('Enter the 6-digit code')}</h2>
                  <p>{useBackup ? t('Each backup code works once.') : t('Open your authenticator app and type the code shown for NexMarket.')}</p>
                </div>
                {useBackup ? (
                  <label className="ln-field">
                    <span>{t('Backup code')}</span>
                    <input id="code-input" type="text" value={code} onChange={(e) => setCode(e.target.value)} autoComplete="one-time-code"
                      autoCapitalize="characters" spellCheck={false} maxLength={12} required />
                  </label>
                ) : (
                  <CodeBoxes value={code} onChange={setCode} />
                )}
                <label className="lg-check">
                  <input type="checkbox" checked={trustDevice} onChange={(e) => setTrustDevice(e.target.checked)} />
                  <span>{t('Don’t ask again on this device for 30 days')}</span>
                </label>
                {error && (
                  <div className="lg-note is-bad" role="alert">
                    {lockLeft > 0 ? <>{t('Too many wrong tries. Try again in')} <strong>{mmss}</strong>.</> : error}
                  </div>
                )}
                <button type="submit" className="ln-submit" disabled={isLoading || lockLeft > 0 || (useBackup ? !code.trim() : code.replace(/\D/g, '').length < 6)}>
                  {isLoading ? t('Signing in…') : t('Sign in')}
                </button>
                <button type="button" className="ln-link is-center" onClick={() => { setUseBackup(!useBackup); setCode(''); setError(''); }}>
                  {useBackup ? t('Use the app’s code instead') : t('Use a backup code instead')}
                </button>
                <p className="ln-small">{t('Lost your phone? Ask an admin to reset your sign-in code from Settings › Security.')}</p>
              </form>
            ) : (
              <form onSubmit={handleFormSubmit} className="ln-form" noValidate>
                <div className="ln-title">
                  <h2>{t('Sign in')}</h2>
                  <p>{t('Welcome back. Pick up where your team left off.')}</p>
                </div>

                {orgSaved && orgFound && !editOrg ? (
                  <div className="ln-org">
                    <span className="ln-org-ico" aria-hidden="true"><svg width={20} height={20} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round"><path d="M3 21h18" /><path d="M5 21V7l7-4 7 4v14" /><path d="M10 9h4M12 7v4" /></svg></span>
                    <span className="ln-org-text"><span>{t('Organisation')}</span><strong>{orgFound.name}</strong></span>
                    <button type="button" className="ln-link" onClick={() => { setEditOrg(true); setTimeout(() => document.getElementById('org-input')?.focus(), 0); }}>{t('Change')}</button>
                  </div>
                ) : (
                  <label className="ln-field">
                    <span>{t('Organisation')}</span>
                    <input id="org-input" type="text" value={org} onChange={(e) => setOrgName(e.target.value)} autoComplete="organization"
                      autoCapitalize="none" spellCheck={false} placeholder={t('e.g. citylab')} maxLength={30} aria-describedby="org-hint" />
                    <span id="org-hint" className={`lg-hint${orgFound === null ? ' is-warn' : orgFound ? ' is-good' : ''}`}>
                      {orgFound ? orgFound.name : orgFound === null ? t('We don’t know this organisation. Check the name.') : t('The short name your organisation chose. Leave empty if you were not given one.')}
                    </span>
                  </label>
                )}

                <label className="ln-field">
                  <span>{t('User ID, phone or email')}</span>
                  <input id="userid-input" type="text" value={userId} onChange={(e) => setUserId(e.target.value)} autoComplete="username"
                    autoCapitalize="none" spellCheck={false} placeholder={t('e.g. MKT-1001')} maxLength={120} required />
                </label>

                <div className="ln-field">
                  <span className="ln-label-row">
                    <label htmlFor="password-input">{t('Password')}</label>
                    <Link href={`/forgot${org.trim() ? `?org=${encodeURIComponent(org.trim().toLowerCase())}` : ''}`}>{t('Forgot password?')}</Link>
                  </span>
                  <span className="lg-pw">
                    <input id="password-input" type={showPassword ? 'text' : 'password'} value={password} onChange={(e) => setPassword(e.target.value)}
                      onKeyUp={caps} onKeyDown={caps} onBlur={() => setCapsLock(false)} autoComplete="current-password" maxLength={200} required />
                    <button type="button" className="lg-eye" onClick={() => setShowPassword(!showPassword)} aria-label={showPassword ? t('Hide password') : t('Show password')} aria-pressed={showPassword}>
                      {showPassword ? (
                        <svg width={20} height={20} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M9.9 4.2A10 10 0 0 1 12 4c6.5 0 10 8 10 8a17 17 0 0 1-2.2 3.2M6.6 6.6A17 17 0 0 0 2 12s3.5 8 10 8a10 10 0 0 0 5.4-1.6M3 3l18 18M9.9 9.9a3 3 0 0 0 4.2 4.2" /></svg>
                      ) : (
                        <svg width={20} height={20} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12Z" /><circle cx="12" cy="12" r="3" /></svg>
                      )}
                    </button>
                  </span>
                  {capsLock && <span className="ln-caps">{t('Caps Lock is on.')}</span>}
                </div>

                <label className="lg-check">
                  <input type="checkbox" checked={remember} onChange={(e) => setRemember(e.target.checked)} />
                  <span>{t('Keep my User ID on this device')}</span>
                </label>

                {signedOutReason && !error && (
                  <div className="lg-note is-warn" role="status">
                    {signedOutReason} {t('Each person can be signed in on one laptop or desktop, one tablet and one phone at a time.')}
                  </div>
                )}
                {error && (
                  <div className="lg-note is-bad" role="alert">
                    {lockLeft > 0 ? <>{t('Too many wrong passwords. Try again in')} <strong>{mmss}</strong>{t(', or ask your admin to reset your password.')}</> : error}
                  </div>
                )}

                <button type="submit" className="ln-submit" disabled={isLoading || lockLeft > 0 || !userId.trim() || !password}>
                  {isLoading ? t('Signing in…') : lockLeft > 0 ? `${t('Locked')} · ${mmss}` : t('Sign in')}
                </button>

                <p className="ln-safe">
                  <svg width={16} height={16} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><rect x="3" y="11" width="18" height="11" rx="2" /><path d="M7 11V7a5 5 0 0 1 10 0v4" /></svg>
                  <span>{t('Never share your password, even with the NexMarket team.')}</span>
                </p>
              </form>
            )}
          </div>
        </div>
        <p className="ln-foot">{t('New organisation?')} <Link href="/signup">{t('Create an account')}</Link> · {t('One sign-in per laptop, tablet and phone')}</p>
      </main>
    </div>
  );
}

const ICON = { width: 20, height: 20, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', strokeWidth: 2, strokeLinecap: 'round' as const, strokeLinejoin: 'round' as const };
const POINTS = [
  { title: 'WhatsApp, ads and camps answered', line: 'Every enquiry gets a reply and a call back.', icon: <svg {...ICON}><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z" /></svg> },
  { title: 'A field team you can see', line: 'Visits and routes from agents’ phones, even with no signal.', icon: <svg {...ICON}><path d="M20 10c0 6-8 12-8 12s-8-6-8-12a8 8 0 0 1 16 0Z" /><circle cx="12" cy="10" r="3" /></svg> },
  { title: 'Results counted as patients', line: 'What each campaign and partner really brought in.', icon: <svg {...ICON}><path d="M3 3v18h18" /><path d="m7 15 4-4 3 3 5-6" /></svg> },
];

/** Six boxes for the authenticator code: typing moves on, Backspace moves back, a pasted code fills them all. */
function CodeBoxes({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const digits = value.replace(/\D/g, '').slice(0, 6).padEnd(6, ' ').split('');
  const refs = useRef<(HTMLInputElement | null)[]>([]);
  useEffect(() => { refs.current[0]?.focus(); }, []);
  const put = (i: number, d: string) => {
    const next = digits.slice();
    next[i] = d || ' ';
    onChange(next.join('').replace(/\s+$/, ''));
  };
  return (
    <div className="ln-code" role="group" aria-label={t('6-digit code')}>
      {digits.map((d, i) => (
        <input key={i} ref={(el) => { refs.current[i] = el; }} id={i === 0 ? 'code-input' : undefined}
          inputMode="numeric" autoComplete={i === 0 ? 'one-time-code' : 'off'} maxLength={6} aria-label={`${t('Digit')} ${i + 1}`}
          value={d.trim()}
          onChange={(e) => {
            const v = e.target.value.replace(/\D/g, '');
            if (v.length > 1) { onChange((digits.slice(0, i).join('').replace(/\s/g, '') + v).slice(0, 6)); refs.current[Math.min(5, i + v.length)]?.focus(); return; }
            put(i, v);
            if (v && i < 5) refs.current[i + 1]?.focus();
          }}
          onKeyDown={(e) => { if (e.key === 'Backspace' && !d.trim() && i > 0) { put(i - 1, ''); refs.current[i - 1]?.focus(); e.preventDefault(); } }}
          onPaste={(e) => { const v = e.clipboardData.getData('text').replace(/\D/g, '').slice(0, 6); if (v) { e.preventDefault(); onChange(v); refs.current[Math.min(5, v.length)]?.focus(); } }} />
      ))}
    </div>
  );
}
