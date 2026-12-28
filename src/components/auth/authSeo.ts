// The questions shown beside the sign-in and sign-up forms, and given to search engines as FAQ structured data.
// One list for both, so what Google reads is always what people see on the page.

export interface Faq { q: string; a: string }

export const SIGNIN_FAQ: Faq[] = [
  { q: 'What is NexMarket?', a: 'A CRM that helps healthcare teams turn enquiries, reviews and field visits into booked patients.' },
  { q: 'Does it work in Hindi?', a: 'Yes. Each person picks English or Hindi, and replies go out in the patient’s language.' },
  { q: 'Does the field app need signal?', a: 'No. Visits are saved on the phone and sent when it is back online.' },
];

export const SIGNUP_FAQ: Faq[] = [
  { q: 'Who can create an account?', a: 'The owner or manager of a hospital, clinic, lab, pharmacy or diagnostic centre.' },
  { q: 'Can I add my team later?', a: 'Yes. As admin you add each person with their mobile number, and they sign in with it.' },
  { q: 'Does it work on a phone?', a: 'Yes. NexMarket runs on laptops, tablets and phones, and each person sees what their role allows.' },
];

/** schema.org FAQPage for a page's questions (English, as search engines index the page). */
export function faqJsonLd(faq: Faq[]): string {
  return JSON.stringify({
    '@context': 'https://schema.org',
    '@type': 'FAQPage',
    mainEntity: faq.map((f) => ({ '@type': 'Question', name: f.q, acceptedAnswer: { '@type': 'Answer', text: f.a } })),
  }).replace(/</g, '\\u003c');
}
