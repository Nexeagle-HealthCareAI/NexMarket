import type { Metadata } from 'next';
import { headers } from 'next/headers';
import { SIGNIN_FAQ, faqJsonLd } from '@/components/auth/authSeo';

// The sign-in page is also NexMarket's front door for search: its own title, description and questions.
export async function generateMetadata(): Promise<Metadata> {
  const h = await headers();
  const host = h.get('x-forwarded-host') ?? h.get('host');
  const proto = h.get('x-forwarded-proto') ?? 'https';
  return {
    title: 'NexMarket: marketing software for hospitals and clinics in India | Sign in',
    description:
      'Healthcare marketing CRM for hospitals, clinics, diagnostic centres and labs: WhatsApp enquiries, Google reviews, doctor visits, health camps and ads in one place.',
    ...(host ? { metadataBase: new URL(`${proto}://${host}`), alternates: { canonical: '/login' } } : {}),
    robots: { index: true, follow: true },
    openGraph: {
      title: 'NexMarket: marketing software for hospitals and clinics',
      description: 'WhatsApp enquiries, Google reviews, doctor visits, health camps and ads in one place.',
      type: 'website',
    },
  };
}

export default function LoginLayout({ children }: { children: React.ReactNode }) {
  return (
    <>
      <script type="application/ld+json" dangerouslySetInnerHTML={{ __html: faqJsonLd(SIGNIN_FAQ) }} />
      {children}
    </>
  );
}
