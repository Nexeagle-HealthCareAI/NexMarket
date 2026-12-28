'use client';

import { useEffect, useState } from 'react';
import Link from 'next/link';
import NexMarketLogo from '@/components/NexMarketLogo';
import AuthBanner from '@/components/auth/AuthBanner';
import CodeBoxes from '@/components/auth/CodeBoxes';
import { LANGS, setLang, t, useLang } from '@/lib/i18n';
import { getSignupOptions, sendSignupCode, signUp, SignupError, type SignupOptions } from '@/lib/sync/api-client';

const FALLBACK_KINDS = [
  { key: 'hospital', label: 'Hospital' }, { key: 'clinic', label: 'Clinic' }, { key: 'diagnostic', label: 'Diagnostic centre' },
  { key: 'lab', label: 'Pathology lab' }, { key: 'pharmacy', label: 'Pharmacy' }, { key: 'dialysis', label: 'Dialysis centre' },
  { key: 'other', label: 'Other healthcare' },
];

/** The same rule the server uses: "City Lab & Scans" → "city-lab-scans". */
function suggestKey(name: string): string {
  let s = name.trim().toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^[^a-z]+/, '').replace(/-+$/, '');
  if (s.length > 30) s = s.slice(0, 30).replace(/-+$/, '');
  return s;
}

type Step = 1 | 2 | 3 | 4;
const TITLES: Record<Step, string> = { 1: 'Your organisation', 2: 'About you', 3: 'Set a password', 4: 'Verify your mobile' };
// Which step shows each field the server may send back.
const FIELD_STEP: Record<string, Step> = { orgName: 1, orgKey: 1, kinds: 1, city: 1, name: 2, phone: 2, email: 2, password: 3, agree: 3, code: 4 };

/**
 * Sign-up for a new organisation in four short steps: the organisation, the first admin, a password, then the code sent
 * to their mobile. Nobody types a short sign-in name: it is made from the organisation's name, and everyone signs in
 * with their own mobile number or email.
 */
export default function SignupPage() {
  const lang = useLang();
  const [options, setOptions] = useState<SignupOptions | null>(null);
  const [step, setStep] = useState<Step>(1);
  const [orgName, setOrgName] = useState('');
  // Used only when the name gives no short name of its own (written in Hindi or Bangla, say).
  const [fallbackKey] = useState(() => `org-${Math.random().toString(36).slice(2, 8)}`);
  const [kinds, setKinds] = useState<string[]>([]);
  const [city, setCity] = useState('');
  const [name, setName] = useState('');
  const [phone, setPhone] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [agree, setAgree] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [fields, setFields] = useState<Record<string, string>>({});
  const [sentTo, setSentTo] = useState<{ email: boolean; whatsapp: boolean; minutes: number } | null>(null);
  const [code, setCode] = useState('');
  const [sending, setSending] = useState(false);
  const [resent, setResent] = useState(false);
  const [done, setDone] = useState<{ key: string; name: string; userId: string } | null>(null);

  useEffect(() => {
    let live = true;
    getSignupOptions().then((o) => { if (live) setOptions(o); }).catch(() => { if (live) setOptions({ open: true, kinds: FALLBACK_KINDS }); });
    return () => { live = false; };
  }, []);

  const suggested = suggestKey(orgName);
  const orgKey = suggested.length >= 3 ? undefined : fallbackKey;   // undefined: the server makes it, adding -2… if taken
  const verify = !!options?.verify;
  const emailNeeded = verify && !options?.verifyWhatsApp;
  const digits = phone.replace(/\D/g, '').slice(-10);

  // A field's error goes away as soon as the person starts fixing it.
  const fixed = (...keys: string[]) => { setError(''); setFields((f) => (keys.some((k) => f[k]) ? Object.fromEntries(Object.entries(f).filter(([k]) => !keys.includes(k))) : f)); };
  const toggleKind = (k: string) => { fixed('kinds'); setKinds((list) => (list.includes(k) ? list.filter((x) => x !== k) : [...list, k])); };

  const pwRules = [
    { ok: password.length >= 8, text: 'At least 8 characters' },
    { ok: /[a-zA-Z]/.test(password) && /\d/.test(password), text: 'A letter and a number' },
    { ok: password.length > 0 && !(digits.length === 10 && password.includes(digits)) && !name.trim().toLowerCase().split(/\s+/).some((w) => w.length > 2 && password.toLowerCase().includes(w)), text: 'Not your mobile number or name' },
  ];

  function check(s: Step): Record<string, string> {
    const bad: Record<string, string> = {};
    if (s === 1) {
      if (orgName.trim().length < 2) bad.orgName = 'Enter the organisation’s name.';
      if (kinds.length === 0) bad.kinds = 'Choose what your organisation is.';
    }
    if (s === 2) {
      if (name.trim().length < 2) bad.name = 'Enter your name.';
      if (digits.length !== 10) bad.phone = 'Enter a 10-digit mobile number.';
      if (email.trim() && !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email.trim())) bad.email = 'This email address doesn’t look right.';
      else if (!email.trim() && emailNeeded) bad.email = 'Enter your email: the code is sent there.';
    }
    if (s === 3) {
      if (password.length < 8) bad.password = 'Use a password of at least 8 characters.';
      else if (!pwRules[1].ok) bad.password = 'Use at least one letter and one number in the password.';
      if (!agree) bad.agree = 'Please confirm this before you continue.';
    }
    return bad;
  }

  const details = () => ({ orgName: orgName.trim(), orgKey, kinds, city: city.trim() || undefined, name: name.trim(), phone, email: email.trim() || undefined, password });

  /** A server error goes to the step that shows the field. */
  function failed(err: unknown) {
    if (err instanceof SignupError) {
      setError(err.message); setFields(err.fields);
      const first = Object.keys(err.fields).map((k) => FIELD_STEP[k]).filter(Boolean).sort()[0];
      if (first && first < 4) { setSentTo(null); setStep(first); }
    } else setError(t('Something went wrong. Please try again.'));
  }

  async function sendCode(): Promise<boolean> {
    setSending(true);
    try {
      const r = await sendSignupCode({ phone, email: email.trim() || undefined, orgName: orgName.trim() });
      if (!r.needed) return false;
      setSentTo({ email: !!r.email, whatsapp: !!r.whatsapp, minutes: r.minutes ?? 10 });
      return true;
    } finally { setSending(false); }
  }

  async function create(withCode?: string) {
    setBusy(true);
    try { setDone(await signUp({ ...details(), code: withCode })); }
    catch (err) { failed(err); }
    finally { setBusy(false); }
  }

  const focusFirst = (bad: Record<string, string>) => setTimeout(() => document.getElementById(`su-${Object.keys(bad)[0]}`)?.focus(), 0);

  async function next(e: React.FormEvent) {
    e.preventDefault();
    if (busy || sending) return;
    const bad = check(step);
    setFields(bad); setError('');
    if (Object.keys(bad).length > 0) { focusFirst(bad); return; }
    if (step < 3) { setStep((step + 1) as Step); return; }
    // Step 3 done: send the code (step 4), or create straight away when this server checks no code.
    if (verify) {
      setCode(''); setResent(false);
      try { if (await sendCode()) { setStep(4); return; } } catch (err) { failed(err); return; }
    }
    await create();
  }

  async function submitCode(e: React.FormEvent) {
    e.preventDefault();
    if (busy) return;
    const d = code.replace(/\D/g, '');
    if (d.length !== 6) { setFields({ code: t('Enter the 6-digit code.') }); return; }
    setFields({}); setError('');
    await create(d);
  }

  async function sendAgain() {
    if (sending) return;
    setError(''); setFields({}); setResent(false);
    try { if (await sendCode()) setResent(true); } catch (err) { failed(err); }
  }

  const back = () => { setError(''); setFields({}); setStep((Math.max(1, step - 1)) as Step); };
  const err = (k: string) => (fields[k] ? <span className="lg-hint is-bad" role="alert">{t(fields[k])}</span> : null);
  const kindList = options?.kinds?.length ? options.kinds : FALLBACK_KINDS;
  const phoneEnd = digits.slice(-4);
  const where = sentTo ? [sentTo.whatsapp ? `${t('WhatsApp on the number ending')} ${phoneEnd}` : null, sentTo.email ? email.trim() : null].filter(Boolean).join(` ${t('and')} `) : '';

  const progress = (
    <div className="au-steps">
      <span>{t('Step')} {step} {t('of')} 4</span>
      <div role="progressbar" aria-valuemin={1} aria-valuemax={4} aria-valuenow={step} aria-label={`${t('Step')} ${step} ${t('of')} 4`}>
        {[1, 2, 3, 4].map((n) => <span key={n} className={n <= step ? 'is-on' : ''} />)}
      </div>
    </div>
  );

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
          {done ? (
            <div className="ln-form">
              <div className="ln-title">
                <h2>{t('Your organisation is ready')}</h2>
                <p><strong>{done.name}</strong> {t('has been set up, and you are its admin.')}</p>
              </div>
              <dl className="lg-facts">
                <div><dt>{t('Sign in with')}</dt><dd>{t('Your mobile number')} {phoneEnd ? `…${phoneEnd}` : ''}</dd></div>
                <div><dt>{t('Password')}</dt><dd>{t('The one you just chose')}</dd></div>
              </dl>
              <p className="ln-small">{t('Your team signs in the same way, with the mobile number or email you add for each person.')}</p>
              <Link className="ln-submit au-link-btn" href="/login">{t('Go to sign in')}</Link>
            </div>
          ) : options && !options.open ? (
            <div className="ln-form">
              <div className="lg-note is-warn" role="status">{t('New sign-ups are closed at the moment. Please try again later.')}</div>
              <Link className="ln-submit au-link-btn" href="/login">{t('Back to sign in')}</Link>
            </div>
          ) : busy ? (
            <div className="lg-busy" role="status">
              <span className="lg-spinner spin" aria-hidden="true" />
              <strong>{t('Setting up')} {orgName.trim()}…</strong>
              <span>{t('This can take up to a minute. Please keep this page open.')}</span>
            </div>
          ) : step === 4 && sentTo ? (
            <form onSubmit={submitCode} className="ln-form" noValidate>
              {progress}
              <div className="ln-title">
                <h2>{t(TITLES[4])}</h2>
                <p>{resent ? `${t('A new code is on its way.')} ` : ''}{t('We sent a 6-digit code to')} {where}. {t('It works for')} {sentTo.minutes} {t('minutes.')}</p>
              </div>
              <CodeBoxes value={code} onChange={(v) => { fixed('code'); setCode(v); }} />
              {err('code')}
              {error && !fields.code && <div className="lg-note is-bad" role="alert">{error}</div>}
              <div className="au-row">
                <button type="button" className="au-ghost" onClick={() => { setSentTo(null); setStep(2); setError(''); setFields({}); }}>{t('Change number')}</button>
                <button type="submit" className="ln-submit" disabled={code.replace(/\D/g, '').length < 6}>{t('Create account')}</button>
              </div>
              <p className="ln-small">
                {t('Nothing arrived?')} <button type="button" className="ln-link" onClick={sendAgain} disabled={sending}>{sending ? t('Sending…') : t('Send it again')}</button>
              </p>
            </form>
          ) : (
            <form onSubmit={next} className="ln-form" noValidate>
              {progress}
              <div className="ln-title">
                <h2>{t(TITLES[step])}</h2>
                {step === 2 && orgName.trim() && <p>{t('You will be the admin for')} {orgName.trim()}.</p>}
                {step === 3 && <p>{t('You will use it with your mobile number to sign in.')}</p>}
              </div>

              {step === 1 && (
                <>
                  <label className="ln-field">
                    <span>{t('Organisation name')}</span>
                    <input id="su-orgName" type="text" value={orgName} onChange={(e) => { fixed('orgName', 'orgKey'); setOrgName(e.target.value); }} autoComplete="organization" maxLength={80} placeholder={t('e.g. City Lab & Scans')} required />
                    {err('orgName') ?? err('orgKey')}
                  </label>
                  <fieldset className="lg-kinds" id="su-kinds" tabIndex={-1}>
                    <legend>{t('What kind?')} <span>{t('Pick all that apply')}</span></legend>
                    <div>
                      {kindList.map((k) => (
                        <label key={k.key} className={kinds.includes(k.key) ? 'is-on' : ''}>
                          <input type="checkbox" checked={kinds.includes(k.key)} onChange={() => toggleKind(k.key)} />
                          <span>{t(k.label)}</span>
                        </label>
                      ))}
                    </div>
                    {err('kinds')}
                  </fieldset>
                  <label className="ln-field">
                    <span>{t('City')} <span className="au-field-opt">({t('optional')})</span></span>
                    <input id="su-city" type="text" value={city} onChange={(e) => setCity(e.target.value)} autoComplete="address-level2" maxLength={60} />
                  </label>
                </>
              )}

              {step === 2 && (
                <>
                  <label className="ln-field">
                    <span>{t('Your full name')}</span>
                    <input id="su-name" type="text" value={name} onChange={(e) => { fixed('name'); setName(e.target.value); }} autoComplete="name" maxLength={80} required />
                    {err('name')}
                  </label>
                  <label className="ln-field">
                    <span>{t('Mobile number')}</span>
                    <span className="au-phone">
                      <span aria-hidden="true">+91</span>
                      <input id="su-phone" type="tel" inputMode="numeric" value={phone} onChange={(e) => { fixed('phone'); setPhone(e.target.value); }} autoComplete="tel-national" maxLength={16} required aria-describedby="su-phone-hint" />
                    </span>
                    {fields.phone ? err('phone') : <span id="su-phone-hint" className="lg-hint">{verify ? t('You will sign in with this number. A code is sent to it in step 4.') : t('You will sign in with this number.')}</span>}
                  </label>
                  <label className="ln-field">
                    <span>{t('Email')} {emailNeeded ? null : <span className="au-field-opt">({t('optional')})</span>}</span>
                    <input id="su-email" type="email" value={email} onChange={(e) => { fixed('email'); setEmail(e.target.value); }} autoComplete="email" autoCapitalize="none" spellCheck={false} maxLength={120} placeholder="name@hospital.in" />
                    {err('email')}
                  </label>
                </>
              )}

              {step === 3 && (
                <>
                  <label className="ln-field">
                    <span>{t('Password')}</span>
                    <span className="lg-pw">
                      <input id="su-password" type={showPassword ? 'text' : 'password'} value={password} onChange={(e) => { fixed('password'); setPassword(e.target.value); }} autoComplete="new-password" maxLength={200} required aria-describedby="su-rules" />
                      <button type="button" className="lg-eye" onClick={() => setShowPassword(!showPassword)} aria-label={showPassword ? t('Hide password') : t('Show password')} aria-pressed={showPassword}>
                        <svg width={20} height={20} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12Z" /><circle cx="12" cy="12" r="3" /></svg>
                      </button>
                    </span>
                    {err('password')}
                  </label>
                  <ul id="su-rules" className="au-rules" aria-label={t('Password rules')}>
                    {pwRules.map((r) => (
                      <li key={r.text} className={r.ok ? 'is-ok' : ''}>
                        {r.ok
                          ? <svg width={18} height={18} viewBox="0 0 24 24" fill="none" stroke="#0A7A4B" strokeWidth={2.6} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M20 6 9 17l-5-5" /></svg>
                          : <svg width={18} height={18} viewBox="0 0 24 24" fill="none" stroke="#8795A1" strokeWidth={2.2} aria-hidden="true"><circle cx="12" cy="12" r="8" /></svg>}
                        <span>{t(r.text)}</span>
                      </li>
                    ))}
                  </ul>
                  <label className="lg-check" htmlFor="su-agree">
                    <input id="su-agree" type="checkbox" checked={agree} onChange={(e) => { fixed('agree'); setAgree(e.target.checked); }} />
                    <span>{t('I am allowed to create this account for this organisation.')}</span>
                  </label>
                  {err('agree')}
                </>
              )}

              {error && !Object.keys(fields).length && <div className="lg-note is-bad" role="alert">{error}</div>}

              <div className="au-row">
                {step > 1 && <button type="button" className="au-ghost" onClick={back}>{t('Back')}</button>}
                <button type="submit" className="ln-submit" disabled={sending}>
                  {step < 3 ? t('Continue') : sending ? t('Sending your code…') : verify ? t('Send code') : t('Create account')}
                </button>
              </div>
            </form>
          )}
        </div>

        {!done && (
          <p className="au-alt-line">{t('Already have an account?')} <Link href="/login">{t('Sign in')}</Link></p>
        )}
      </main>

      <AuthBanner kind="signup" />
    </div>
  );
}
