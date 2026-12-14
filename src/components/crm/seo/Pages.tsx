'use client';

import { Fragment, useMemo, useState } from 'react';
import Link from 'next/link';
import { ChevronDown, ChevronRight, ExternalLink } from 'lucide-react';
import { Pill } from '@/components/crm/ui';
import { when, type PagesData, type SeoPageRow, type Tone } from './shared';

const INDEX: Record<string, [string, Tone]> = {
  indexed: ['In Google', 'ok'], not_indexed: ['Not in Google', 'bad'], hidden: ['Hidden on purpose', 'neutral'],
  should_hide: ['Should be hidden', 'warn'], error: ['Could not check', 'warn'],
};

function Detail({ p, site }: { p: SeoPageRow; site?: string | null }) {
  return (
    <div className="seo-page-detail">
      {p.issues.length > 0 && <ul className="ws-fixes">{p.issues.map((i) => <li key={i}>{i}</li>)}</ul>}
      <dl className="seo-dl">
        <dt>Title</dt><dd>{p.title || <span className="crm-sub">none</span>} {p.title && <span className="crm-sub">({p.title.length} letters)</span>}</dd>
        <dt>Description</dt><dd>{p.description || <span className="crm-sub">none</span>} {p.description && <span className="crm-sub">({p.description.length} letters)</span>}</dd>
        <dt>Main heading</dt><dd>{p.h1 === 1 ? 'one, as it should be' : `${p.h1} found`}</dd>
        <dt>Language</dt><dd>{p.lang || 'not set'}</dd>
        <dt>Structured data</dt><dd>{p.schema.length ? p.schema.join(', ') : 'none'}</dd>
        <dt>Pictures</dt><dd>{p.images} {p.imagesNoAlt > 0 && <span className="crm-sub">({p.imagesNoAlt} without a description)</span>}</dd>
        <dt>Words</dt><dd>{p.words}</dd>
        <dt>Links</dt><dd>{p.linksIn} other pages link here; this page links to {p.linksOut}</dd>
        {p.brokenLinks.length > 0 && <><dt>Broken links</dt><dd>{p.brokenLinks.join(', ')}</dd></>}
        <dt>Towns named</dt><dd>{p.towns.join(', ') || 'none'}</dd>
        <dt>In the sitemap</dt><dd>{p.inSitemap ? 'yes' : 'no'}</dd>
        {p.indexReason && <><dt>Google</dt><dd>{p.indexReason}</dd></>}
        {p.redirectTo && <><dt>Moves to</dt><dd>{p.redirectTo}</dd></>}
      </dl>
      <div className="seo-todo-actions">
        {p.itemId && <Link className="ws-link" href={`/admin/website?id=${encodeURIComponent(p.itemId)}`}>Open in Manage website</Link>}
        {site && <a className="ws-link" href={`${site}${p.path}`} target="_blank" rel="noreferrer">Open page <ExternalLink size={12} aria-hidden /></a>}
      </div>
    </div>
  );
}

/** Pages: every page the check found, with its problems, Google index state and search figures. */
export function SeoPages({ data }: { data: PagesData }) {
  const [onlyIssues, setOnlyIssues] = useState(true);
  const [q, setQ] = useState('');
  const [open, setOpen] = useState<string | null>(null);
  const rows = useMemo(() => data.pages
    .filter((p) => !onlyIssues || p.issues.length > 0 || p.index === 'not_indexed' || p.index === 'should_hide')
    .filter((p) => !q || p.path.toLowerCase().includes(q.toLowerCase()) || (p.title ?? '').toLowerCase().includes(q.toLowerCase()))
    .sort((a, b) => b.issues.length - a.issues.length || b.impressions - a.impressions), [data.pages, onlyIssues, q]);
  const withIssues = data.pages.filter((p) => p.issues.length > 0).length;

  if (!data.crawledAt) return <section className="crm-card ws-card"><p style={{ margin: 0 }}>The website has not been checked yet. Press “Check the website now” above; it takes a minute or two.</p></section>;
  return (
    <section className="crm-card ws-card">
      <div className="ws-card-head">
        <h2 className="ws-h2">Pages <span className="crm-sub">({data.pages.length} found, {withIssues} with problems; checked {when(data.crawledAt)})</span></h2>
      </div>
      {data.error && <p className="ws-warn">{data.error}</p>}
      {!data.robotsOk && <p className="ws-warn">robots.txt: {data.robotsNote}</p>}
      {data.sitemapBroken.length > 0 && <p className="ws-warn">The sitemap lists {data.sitemapBroken.length} pages that do not open: {data.sitemapBroken.slice(0, 5).join(', ')}{data.sitemapBroken.length > 5 ? '…' : ''}</p>}
      {data.searchError && <p className="crm-sub">Search figures could not be loaded: {data.searchError}</p>}
      <div className="seo-filters">
        <label ><input type="checkbox" checked={onlyIssues} onChange={(e) => setOnlyIssues(e.target.checked)} /> Only pages that need work</label>
        <input className="crm-input" placeholder="Find a page" value={q} onChange={(e) => setQ(e.target.value)} aria-label="Find a page" />
      </div>
      <div className="crm-table-wrap"><table className="crm-table seo-pages">
        <thead><tr><th aria-label="Expand" /><th>Page</th><th>Google</th><th>Problems</th><th>Shown (28 days)</th><th>Visits</th><th>Place</th></tr></thead>
        <tbody>{rows.map((p) => {
          const [label, tone] = INDEX[p.index ?? ''] ?? ['Not checked', 'neutral'];
          const isOpen = open === p.path;
          return (
            <Fragment key={p.path}>
              <tr className="is-clickable" onClick={() => setOpen(isOpen ? null : p.path)}>
                <td><button type="button" className="ws-link" aria-expanded={isOpen} aria-label={isOpen ? 'Hide details' : 'Show details'}>{isOpen ? <ChevronDown size={14} /> : <ChevronRight size={14} />}</button></td>
                <td><strong>{p.itemTitle || p.title || p.path}</strong><div className="crm-sub">{p.path}{p.status !== 200 ? ` · status ${p.status}` : ''}</div></td>
                <td><Pill tone={tone}>{label}</Pill></td>
                <td className="ws-num">{p.issues.length || <span className="crm-sub">none</span>}</td>
                <td className="ws-num">{Math.round(p.impressions)}</td>
                <td className="ws-num">{Math.round(p.clicks)}</td>
                <td className="ws-num">{p.position > 0 ? p.position.toFixed(1) : '–'}</td>
              </tr>
              {isOpen && <tr className="seo-detail-row"><td colSpan={7}><Detail p={p} site={data.site} /></td></tr>}
            </Fragment>
          );
        })}</tbody>
      </table></div>
      {rows.length === 0 && <p className="crm-sub" style={{ margin: 0 }}>No pages match.</p>}
    </section>
  );
}
