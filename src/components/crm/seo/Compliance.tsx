'use client';

import Link from 'next/link';
import { Pill } from '@/components/crm/ui';

export interface RuleHit { text: string; why: string; rule: 'nmc' | 'house' | 'google-reviews' | 'google-ads'; level: 'fix' | 'check' | 'note' }
export interface RuleItem { source: 'website' | 'post' | 'review' | 'template'; id: string; title: string; status: string; link: string; hits: RuleHit[] }
export interface ComplianceData {
  at: string; read: { pages: number; posts: number; reviewTemplate?: string | null };
  fix: number; check: number; notes: number; reviewOk: boolean | null; items: RuleItem[]; errors: string[];
}

const SOURCE: Record<RuleItem['source'], string> = { website: 'Website page', post: 'Post', review: 'Review request', template: 'WhatsApp template' };
const RULE: Record<RuleHit['rule'], string> = { nmc: 'NMC rules', house: 'Hospital rules', 'google-reviews': 'Google review rules', 'google-ads': 'Google ad rules' };
const TONE = { fix: 'bad', check: 'warn', note: 'info' } as const;
const LEVEL = { fix: 'Change this', check: 'Check this', note: 'Good to know' } as const;

/** Rules check: every sentence on the website, in posts and in WhatsApp templates that breaks a rule, in one list. */
export function SeoComplianceTab({ data }: { data: ComplianceData }) {
  return (
    <div className="seo-today">
      <section className="crm-card ws-card">
        <div className="ws-card-head"><h2 className="ws-h2">Rules check</h2></div>
        <div className="seo-figs">
          <div><strong>{data.fix}</strong><span>sentences to change</span></div>
          <div><strong>{data.check}</strong><span>to check</span></div>
          <div><strong>{data.notes}</strong><span>notes on ads</span></div>
          <div>
            <strong>{data.reviewOk == null ? '–' : data.reviewOk ? 'OK' : 'Fix'}</strong>
            <span>{data.reviewOk == null ? 'no review-request template found' : `review request (${data.read.reviewTemplate})`}</span>
          </div>
        </div>
        <p className="crm-sub" style={{ margin: 0 }}>
          Read just now: {data.read.pages} website pages (working copies), {data.read.posts} posts from the last 90 days and the WhatsApp templates. It checks the NMC advertising rules (no best or top, no promises, no price offers, no patient stories, no comparisons), the hospital&apos;s own rules (no medicine names, doses or fees), Google&apos;s review rules (no rewards, no asking only happy patients) and the words that make Google limit an ad on a service page. It only points at sentences; changes go through the usual approval.
        </p>
        {data.errors.map((e) => <p key={e} className="ws-warn" style={{ margin: 0 }}>{e}</p>)}
      </section>

      <section className="crm-card ws-card" aria-label="Sentences">
        {data.items.length === 0 ? <p className="crm-sub" style={{ margin: 0 }}>Nothing breaks a rule right now.</p> : (
          <ul className="seo-checks">
            {data.items.map((i) => (
              <li key={`${i.source}-${i.id}`}>
                <span />
                <div>
                  <div className="seo-todo-head">
                    <strong>{i.title || '(no title)'}</strong>
                    <Pill tone="neutral">{SOURCE[i.source]}</Pill>
                    <Pill tone="neutral">{i.status}</Pill>
                    {i.link.startsWith('http') ? <a className="ws-link" href={i.link} target="_blank" rel="noreferrer">Open</a> : <Link className="ws-link" href={i.link}>Open</Link>}
                  </div>
                  {i.hits.map((h) => (
                    <div key={h.text} className="seo-rule-hit">
                      <div className="seo-todo-tags"><Pill tone={TONE[h.level]}>{LEVEL[h.level]}</Pill><Pill tone="neutral">{RULE[h.rule]}</Pill></div>
                      <q>{h.text}</q>
                      <span>{h.why}</span>
                    </div>
                  ))}
                </div>
              </li>
            ))}
          </ul>
        )}
      </section>
    </div>
  );
}
