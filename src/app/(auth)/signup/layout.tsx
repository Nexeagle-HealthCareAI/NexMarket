import type { Metadata } from 'next';
import { headers } from 'next/headers';
import { SIGNUP_FAQ, faqJsonLd } from '@/components/auth/authSeo';

export async function generateMetadata(): Promise<Metadata> {
  const h = await headers();
  const host = h.get('x-forwarded-host') ?? h.get('host');
  const proto = h.get('x-forwarded-proto') ?? 'https';
  return {
    title: 'Start NexMarket for your hospital, clinic or diagnostic centre | Create an account',
    description:
      'Set up NexMarket in four short steps: your organisation, about you, a password and a code to your mobile. Then add your team and connect WhatsApp, Google and your website.',
    ...(host ? { metadataBase: new URL(`${proto}://${host}`), alternates: { canonical: '/signup' } } : {}),
    robots: { index: true, follow: true },
  };
}

export default function SignupLayout({ children }: { children: React.ReactNode }) {
  return (
    <>
      <script type="application/ld+json" dangerouslySetInnerHTML={{ __html: faqJsonLd(SIGNUP_FAQ) }} />
      {children}
    </>
  );
}
