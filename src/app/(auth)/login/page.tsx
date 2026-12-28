'use client';

import { isDashboardRole, rememberPlace } from '@/lib/crm/access';
import { useEffect, useState, useSyncExternalStore } from 'react';
import { useRouter } from 'next/navigation';
import Link from 'next/link';
import { loginWithPassword, syncPull, SIGNED_OUT_KEY, getOrg, setOrg, findSignInOrgs, SignInError, type SignInOrg } from '@/lib/sync/api-client';
import { setSyncStateValue, isLocalDatabaseEmpty, getOrCreateDeviceId, db } from '@/lib/db';
import { refreshReferenceData } from '@/lib/sync/seeder';
import { useAgentStore } from '@/store/agent-store';
import type { LocalContact, LocalVisit, LocalShift, LocalReferral, LocalPanchayat } from '@/lib/db/schema';
import PwaInstallPrompt from '@/components/PwaInstallPrompt';
import NexMarketLogo from '@/components/NexMarketLogo';
import AuthBanner from '@/components/auth/AuthBanner';
import CodeBoxes from '@/components/auth/CodeBoxes';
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

/** The time now, for the sign-in lock countdown (read in event handlers, never while drawing). */
const clockNow = () => Date.now();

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
  if (status === 401 || status === 400) return { message: text || 'Wrong mobile number, email or password.' };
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
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [error, setError] = useState('');
  const [isLoading, setIsLoading] = useState(false);
  const [isInitializing, setIsInitializing] = useState(false);
  const [capsLock, setCapsLock] = useState(false);
  const [remember, setRemember] = useState(true);
  const [lockedUntil, setLockedUntil] = useState<number | null>(null);
  // Nobody types the organisation: the server finds it from the sign-in. When the same sign-in works in more than one,
  // the person picks one here (only after the password was right).
  const [choices, setChoices] = useState<SignInOrg[] | null>(null);
  const [chosen, setChosen] = useState('');
  // The second step: the password was right, now the 6-digit code from the authenticator app.
  const [codeStep, setCodeStep] = useState(false);
  const [code, setCode] = useState('');
  const [trustDevice, setTrustDevice] = useState(true);
  const [useBackup, setUseBackup] = useState(false);
  const [now, setNow] = useState(() => Date.now());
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
  // Count down a sign-in lock.
  useEffect(() => {
    if (!lockedUntil) return;
    const t = setInterval(() => { const n = Date.now(); setNow(n); if (n >= lockedUntil) setLockedUntil(null); }, 1000);
    return () => clearInterval(t);
  }, [lockedUntil]);
  const lockLeft = lockedUntil ? Math.max(0, Math.ceil((lockedUntil - now) / 1000)) : 0;

  /** Signs in to one organisation (the one the server found, or the one picked). */
  async function performLogin(targetId: string, targetPass: string, orgKey: string) {
    setError('');
    clearSignedOut();
    setIsLoading(true);
    setIsInitializing(true);

    try {
      // Field work saved on this browser belongs to the organisation that was signed in here. Never mix two.
      const wanted = orgKey.trim().toLowerCase();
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
      if (until) { setLockedUntil(until); setNow(clockNow()); }
      setIsInitializing(false);
    } finally {
      setIsLoading(false);
    }
  }

  /** Step one: which organisations this sign-in and password open. One: straight in. More: the person picks. */
  async function findAndSignIn(targetId: string, targetPass: string) {
    setError('');
    clearSignedOut();
    setIsLoading(true);
    try {
      const orgs = await findSignInOrgs(targetId, targetPass);
      if (orgs.length === 0) { setError(t('Wrong mobile number, email or password.')); return; }
      // A link for one organisation (/login?org=…) picks it when the sign-in works there.
      let fromLink = '';
      try { fromLink = (new URLSearchParams(window.location.search).get('org') ?? '').trim().toLowerCase(); } catch { /* no address */ }
      const pick = orgs.length === 1 ? orgs[0] : orgs.find((o) => o.key === fromLink);
      if (pick) { setChosen(pick.key); await performLogin(targetId, targetPass, pick.key); return; }
      setChoices(orgs);
    } catch (err: unknown) {
      if (err instanceof SignInError) {
        setError(err.message);
        if (err.lockedUntil) { setLockedUntil(err.lockedUntil); setNow(clockNow()); }
      } else setError(t('Something went wrong. Please try again.'));
    } finally {
      setIsLoading(false);
    }
  }

  async function handleFormSubmit(e: React.FormEvent) {
    e.preventDefault();
    if (lockLeft > 0) return;
    if (!userId.trim() || !password) {
      setError(t('Enter your mobile number or email, and your password.'));
      return;
    }
    await findAndSignIn(userId.trim(), password);
  }
  const caps = (e: React.KeyboardEvent<HTMLInputElement>) => setCapsLock(e.getModifierState?.('CapsLock') ?? false);
  const mmss = `${Math.floor(lockLeft / 60)}:${String(lockLeft % 60).padStart(2, '0')}`;

  return (
    <div className="au-shell">
      <main className="au-panel">
        <div className="au-top">
          <span className="au-top-brand"><NexMarketLogo size={28} /><span>NexMarket</span></span>
          <div className="ln-langs" role="group" aria-label="Language">
            {LANGS.map((l) => (
              <button key={l.key} type="button" aria-pressed={lang === l.key} onClick={() => setLang(l.key)} lang={l.key}>{l.label}</button>
            ))}
          </div>
        </div>

        <div className="au-form-wrap">
          <PwaInstallPrompt />
            {isInitializing ? (
              <div className="lg-busy" role="status">
                <span className="lg-spinner spin" aria-hidden="true" />
                <strong>{t('Signing you in…')}</strong>
                <span>{t('Getting your data ready.')}</span>
              </div>
            ) : codeStep ? (
              <form onSubmit={(e) => { e.preventDefault(); if (code.trim() && lockLeft === 0) void performLogin(userId.trim(), password, chosen); }} className="ln-form" noValidate>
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
            ) : choices ? (
              <div className="ln-form">
                <button type="button" className="ln-back" onClick={() => { setChoices(null); setError(''); }}>
                  <svg width={20} height={20} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="m15 18-6-6 6-6" /></svg>{t('Back')}
                </button>
                <span className="ln-shield" aria-hidden="true"><svg width={24} height={24} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round"><path d="M3 21h18" /><path d="M5 21V7l7-4 7 4v14" /><path d="M10 9h4M12 7v4" /></svg></span>
                <div className="ln-title">
                  <h2>{t('Which organisation?')}</h2>
                  <p>{t('Your sign-in works in more than one organisation. Choose where to sign in.')}</p>
                </div>
                <ul className="au-orgs">
                  {choices.map((o) => (
                    <li key={o.key}>
                      <button type="button" disabled={isLoading} onClick={() => { setChosen(o.key); setChoices(null); void performLogin(userId.trim(), password, o.key); }}>
                        <span className="au-org-badge" aria-hidden="true">{initials(o.name)}</span>
                        <span className="au-org-name">{o.name}</span>
                        <svg width={20} height={20} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="m9 18 6-6-6-6" /></svg>
                      </button>
                    </li>
                  ))}
                </ul>
                {error && <div className="lg-note is-bad" role="alert">{error}</div>}
                <p className="ln-small">{t('This list shows only after the password is right, so nobody can find where a number is registered.')}</p>
              </div>
            ) : (
              <form onSubmit={handleFormSubmit} className="ln-form" noValidate>
                <div className="ln-title">
                  <h2>{t('Sign in')}</h2>
                  <p>{t('Use the mobile number or email your team added for you.')}</p>
                </div>

                <label className="ln-field">
                  <span>{t('Mobile number or email')}</span>
                  <input id="userid-input" type="text" value={userId} onChange={(e) => setUserId(e.target.value)} autoComplete="username"
                    inputMode="email" autoCapitalize="none" spellCheck={false} maxLength={120} required aria-describedby="userid-hint" />
                  <span id="userid-hint" className="lg-hint">{t('Your User ID also works.')}</span>
                </label>

                <div className="ln-field">
                  <span className="ln-label-row">
                    <label htmlFor="password-input">{t('Password')}</label>
                    <Link href="/forgot">{t('Forgot password?')}</Link>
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
                  <span>{t('Remember my mobile number or email on this device')}</span>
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

        <div className="au-alt">
          <p>{t('New to NexMarket?')}</p>
          <Link href="/signup" className="au-alt-btn">{t('Create an account')}</Link>
        </div>
      </main>

      <AuthBanner kind="signin" />
    </div>
  );
}

/** Two letters for an organisation's badge in the chooser. */
function initials(name: string): string {
  const w = name.split(/\s+/).filter((x) => /[A-Za-z0-9\u0900-\u097F\u0980-\u09FF]/.test(x));
  return ((w[0]?.[0] ?? '') + (w[1]?.[0] ?? '')).toUpperCase() || '·';
}
