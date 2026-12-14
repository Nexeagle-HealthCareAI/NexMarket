import { Fragment, type ReactNode } from 'react';

/** **bold** inside a line, as React nodes (no HTML is ever injected). */
function inline(text: string, key: string): ReactNode[] {
  return text.split(/(\*\*[^*]+\*\*)/g).filter(Boolean).map((p, i) =>
    p.startsWith('**') && p.endsWith('**') && p.length > 4 ? <strong key={`${key}-${i}`}>{p.slice(2, -2)}</strong> : <Fragment key={`${key}-${i}`}>{p}</Fragment>);
}

/**
 * The little Markdown that written analyses use: headings, paragraphs, bullet and numbered lists, **bold** and tables.
 * Built as React elements, so text written through the connector can never run as HTML.
 */
export function Markdown({ text, className }: { text: string; className?: string }) {
  const lines = (text ?? '').replace(/\r/g, '').split('\n');
  const out: ReactNode[] = [];
  let para: string[] = [];
  let list: { kind: 'ul' | 'ol'; items: string[] } | null = null;
  const flushPara = () => { if (para.length) { out.push(<p key={`p${out.length}`}>{inline(para.join(' '), `p${out.length}`)}</p>); para = []; } };
  const flushList = () => {
    if (!list) return;
    const k = `l${out.length}`;
    const items = list.items.map((t, i) => <li key={i}>{inline(t, `${k}-${i}`)}</li>);
    out.push(list.kind === 'ul' ? <ul key={k}>{items}</ul> : <ol key={k}>{items}</ol>);
    list = null;
  };
  for (let i = 0; i < lines.length; i++) {
    const t = lines[i].trim();
    if (!t) { flushPara(); flushList(); continue; }
    const h = /^(#{1,4})\s+(.*)$/.exec(t);
    if (h) {
      flushPara(); flushList();
      const level = Math.min(4, h[1].length + 1);
      const k = `h${out.length}`;
      out.push(level === 2 ? <h2 key={k}>{inline(h[2], k)}</h2> : level === 3 ? <h3 key={k}>{inline(h[2], k)}</h3> : <h4 key={k}>{inline(h[2], k)}</h4>);
      continue;
    }
    if (t.startsWith('|')) {
      flushPara(); flushList();
      const rows: string[][] = [];
      while (i < lines.length && lines[i].trim().startsWith('|')) {
        const cells = lines[i].trim().replace(/^\||\|$/g, '').split('|').map((c) => c.trim());
        if (!cells.every((c) => /^:?-{2,}:?$/.test(c))) rows.push(cells);
        i++;
      }
      i--;
      const k = `t${out.length}`;
      if (rows.length) {
        out.push(
          <div key={k} className="crm-table-wrap md-table"><table className="crm-table">
            <thead><tr>{rows[0].map((c, j) => <th key={j}>{inline(c, `${k}h${j}`)}</th>)}</tr></thead>
            <tbody>{rows.slice(1).map((r, ri) => <tr key={ri}>{r.map((c, j) => <td key={j}>{inline(c, `${k}${ri}-${j}`)}</td>)}</tr>)}</tbody>
          </table></div>,
        );
      }
      continue;
    }
    const b = /^[-*]\s+(.*)$/.exec(t);
    const n = /^\d+[.)]\s+(.*)$/.exec(t);
    if (b || n) {
      flushPara();
      const kind = b ? 'ul' : 'ol';
      if (!list || list.kind !== kind) { flushList(); list = { kind, items: [] }; }
      list.items.push((b ?? n)![1]);
      continue;
    }
    flushList();
    para.push(t);
  }
  flushPara(); flushList();
  return <div className={`md ${className ?? ''}`}>{out}</div>;
}
