'use client';

import NexMarketLogo from '@/components/NexMarketLogo';
import { t, useLang } from '@/lib/i18n';
import { SIGNIN_FAQ, SIGNUP_FAQ } from './authSeo';

const ICON = { width: 24, height: 24, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', strokeWidth: 2, strokeLinecap: 'round' as const, strokeLinejoin: 'round' as const, 'aria-hidden': true };

const FEATURES = [
  { title: 'WhatsApp inbox and booking', line: 'Answer every enquiry, book OPD visits and set call-backs from one inbox.', icon: <svg {...ICON}><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z" /></svg> },
  { title: 'Google reviews and listing', line: 'Reply to reviews and keep the Google Business listing correct.', icon: <svg {...ICON}><path d="m12 2 3 6.5 7 .8-5.2 4.8 1.4 7L12 17.8 5.8 21.1l1.4-7L2 9.3l7-.8z" /></svg> },
  { title: 'Field team and doctor visits', line: 'Visits and routes from agents’ phones, even with no signal.', icon: <svg {...ICON}><path d="M20 10c0 6-8 12-8 12s-8-6-8-12a8 8 0 0 1 16 0Z" /><circle cx="12" cy="10" r="3" /></svg> },
  { title: 'Health camps', line: 'Plan camps, record who came and follow up each person.', icon: <svg {...ICON}><path d="M3 21h18" /><path d="M5 21V8l7-5 7 5v13" /><path d="M9 21v-6h6v6" /></svg> },
  { title: 'Website and SEO', line: 'Pages, keywords and Google rankings for each doctor and service.', icon: <svg {...ICON}><circle cx="11" cy="11" r="7" /><path d="m20 20-3.5-3.5" /></svg> },
  { title: 'Ads counted as patients', line: 'See what each Google and Meta campaign really brought in.', icon: <svg {...ICON}><path d="M3 3v18h18" /><path d="m7 15 4-4 3 3 5-6" /></svg> },
];
const WHO = ['Hospitals', 'Clinics', 'Diagnostic centres', 'Pathology labs', 'Pharmacies', 'Dialysis centres'];
const STEPS = [
  { title: 'Your organisation', line: 'Name, type and city.' },
  { title: 'About you', line: 'Name, mobile and email.' },
  { title: 'A password', line: 'To sign in from any device.' },
  { title: 'Verify mobile', line: 'A 6-digit code confirms it is you.' },
];
const GETS = [
  'A WhatsApp inbox for every enquiry', 'Google reviews and listing in one view', 'A field app for doctor and camp visits',
  'Website pages and SEO for each service', 'Leads followed until they become patients', 'English and Hindi for the whole team',
];

/**
 * The two thirds beside the sign-in and sign-up forms: real headings and text that search engines read (it renders on
 * the server too, so it is in the page's HTML), not a picture. On a phone it follows the form.
 */
export default function AuthBanner({ kind }: { kind: 'signin' | 'signup' }) {
  useLang();
  const faq = kind === 'signin' ? SIGNIN_FAQ : SIGNUP_FAQ;
  return (
    <section className="au-banner" aria-label={t('About NexMarket')}>
      <nav className="au-b-nav" aria-label={t('On this page')}>
        <span className="au-b-brand"><span className="au-b-mark"><NexMarketLogo size={30} /></span><span>NexMarket</span><small>by NexEagle</small></span>
        {kind === 'signin' ? (
          <>
            <a href="#features">{t('Features')}</a>
            <a href="#who">{t('Who it is for')}</a>
            <a href="#questions">{t('Questions')}</a>
          </>
        ) : (
          <>
            <a href="#how">{t('How it works')}</a>
            <a href="#get">{t('What you get')}</a>
            <a href="#questions">{t('Questions')}</a>
          </>
        )}
      </nav>

      <header className="au-b-head">
        <span className="au-b-eyebrow">{kind === 'signin' ? t('Healthcare marketing CRM') : t('Get started')}</span>
        {kind === 'signin' ? (
          <>
            <h1>{t('Marketing software for hospitals, clinics and diagnostic centres in India')}</h1>
            <p>{t('NexMarket brings WhatsApp enquiries, Google reviews, doctor visits, health camps and ads into one place, so every enquiry gets a reply and every patient is counted.')}</p>
          </>
        ) : (
          <>
            <h1>{t('Start NexMarket for your hospital, clinic or diagnostic centre')}</h1>
            <p>{t('Set up your organisation in four short steps, then add your team and connect WhatsApp, Google and your website.')}</p>
          </>
        )}
      </header>

      {kind === 'signin' ? (
        <>
          <div id="features" className="au-b-grid">
            {FEATURES.map((f) => (
              <article key={f.title} className="au-b-card">
                <span className="au-b-ico">{f.icon}</span>
                <h2>{t(f.title)}</h2>
                <p>{t(f.line)}</p>
              </article>
            ))}
          </div>
          <div id="who" className="au-b-block">
            <h2>{t('Who it is for')}</h2>
            <ul className="au-b-chips">{WHO.map((w) => <li key={w}>{t(w)}</li>)}</ul>
          </div>
        </>
      ) : (
        <>
          <ol id="how" className="au-b-steps">
            {STEPS.map((s, i) => (
              <li key={s.title} className="au-b-card">
                <span className="au-b-num">{i + 1}</span>
                <h2>{t(s.title)}</h2>
                <p>{t(s.line)}</p>
              </li>
            ))}
          </ol>
          <div id="get" className="au-b-block">
            <h2>{t('What you get')}</h2>
            <ul className="au-b-ticks">
              {GETS.map((g) => (
                <li key={g}><svg {...ICON} width={20} height={20} strokeWidth={2.4}><path d="M20 6 9 17l-5-5" /></svg>{t(g)}</li>
              ))}
            </ul>
          </div>
        </>
      )}

      <div id="questions" className="au-b-block">
        <h2>{t('Questions')}</h2>
        <div className="au-b-faq">
          {faq.map((q) => (
            <div key={q.q}>
              <h3>{t(q.q)}</h3>
              <p>{t(q.a)}</p>
            </div>
          ))}
        </div>
      </div>

      <footer className="au-b-foot">{t('Made in India for healthcare teams')} · <a href="https://nexeagle.com" rel="noopener">nexeagle.com</a></footer>
    </section>
  );
}
