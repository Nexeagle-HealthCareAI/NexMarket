'use client';

import { Suspense, useMemo, useState } from 'react';
import { useRouter, useSearchParams } from 'next/navigation';
import { BarChart3, ListChecks, Link2, Plus, Signpost } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { canEdit, useAccess } from '@/lib/crm/access';
import { Empty, ErrorBox, friendlyError, Modal, PageHead, rupees, Skeleton, useCopy, useLoader, useToast } from '@/components/crm/ui';
import { QrPosterModal, type QrPosterInfo } from '@/components/crm/QrPoster';
import { ContentReport } from '@/components/crm/leadsources/ContentReport';
import { LinksTab } from '@/components/crm/leadsources/LinksTab';
import { AddSource } from '@/components/crm/leadsources/AddSource';
import { SetupTab, setupSteps } from '@/components/crm/leadsources/SetupTab';
import { LeadProgress } from '@/components/crm/leads/LeadProgress';
import { KINDS, pct, type Hoarding, type LinkItem, type LinksRes, type Report, type Row, type Tab } from '@/components/crm/leadsources/shared';

const PERIODS = [{ d: 1, l: 'Today' }, { d: 7, l: '7 days' }, { d: 30, l: '30 days' }, { d: 90, l: '3 months' }, { d: 365, l: '12 months' }, { d: 0, l: 'All time' }];
const weekFmt = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'UTC' });

export default function LeadSourcesWrap() {
  return (
    <Suspense fallback={<main className="crm-page"><Skeleton h={420} /></main>}>
      <LeadSourcesPage />
    </Suspense>
  );
}

/**
 * Where every lead came from, and how many of them came to the hospital. Three tabs: Overview (all the numbers),
 * Content and links (the work list) and Set up tracking (the one-time jobs). The tab is kept in the address.
 */
function LeadSourcesPage() {
  const { access } = useAccess();
  const editable = canEdit(access, 'whatsapp') || canEdit(access, 'analytics');
  const router = useRouter();
  const params = useSearchParams();
  const asked = params.get('tab');
  const tab: Tab = asked === 'links' || asked === 'setup' ? asked : 'overview';
  const openTab = (t: Tab, item?: string) => {
    const sp = new URLSearchParams();
    if (t !== 'overview') sp.set('tab', t);
    if (item) sp.set('item', item);
    router.replace(`/admin/lead-sources${sp.size ? `?${sp}` : ''}`, { scroll: false });
  };
  const selected = params.get('item');

  const [days, setDays] = useState(90);
  const [showProgress, setShowProgress] = useState(false);
  const progressKey = days === 1 ? 'today' : days === 7 ? '7' : days === 30 ? '30' : days === 90 ? '90' : null;
  const [toast, showToast] = useToast();
  const [copyBox, copy] = useCopy(showToast);
  const report = useLoader(() => crm.get<Report>(`/api/v1/lead-sources/report?days=${days}`), [days]);
  const links = useLoader(() => crm.get<LinksRes>('/api/v1/lead-sources/links'));
  const [editing, setEditing] = useState<LinkItem | null>(null);
  const [adding, setAdding] = useState<{ start: string | null } | null>(null);
  const [qr, setQr] = useState<QrPosterInfo | null>(null);

  const r = report.data;
  const items = useMemo(() => links.data?.items ?? [], [links.data]);
  const steps = useMemo(() => setupSteps(items), [items]);
  const doable = steps.filter((s) => s.action !== 'soon');
  const left = doable.filter((s) => !s.done).length;
  const activeCount = items.filter((l) => l.isActive).length;

  const toggle = async (l: LinkItem) => {
    try { await crm.put(`/api/v1/lead-sources/links/${l.id}`, { isActive: !l.isActive }); void links.reload(); showToast(l.isActive ? 'Paused. Old QR codes still credit leads to it.' : 'Active again.'); }
    catch (e) { showToast(friendlyError(e)); }
  };
  const showQr = (l: LinkItem) => setQr({ title: l.name, sub: `Code ${l.code}`, waLink: l.links.whatsapp, message: l.links.message });

  return (
    <main className="crm-page ls-page">
      <PageHead title="Lead sources" sub="Where every lead came from, and how many became patients.">
        {editable && <button type="button" className="crm-btn" onClick={() => setAdding({ start: null })}><Plus size={16} aria-hidden /> Add a source</button>}
      </PageHead>

      <div className="crm-tabs ls-tabs" role="tablist" aria-label="Lead sources views">
        <button type="button" role="tab" id="ls-tab-overview" aria-controls="ls-panel" aria-selected={tab === 'overview'} className="crm-tab" onClick={() => openTab('overview')}>
          <BarChart3 size={15} aria-hidden /> Overview
        </button>
        <button type="button" role="tab" id="ls-tab-links" aria-controls="ls-panel" aria-selected={tab === 'links'} className="crm-tab" onClick={() => openTab('links')}>
          <Link2 size={15} aria-hidden /> Content and links{links.data && <span className="ls-tab-n">{activeCount}</span>}
        </button>
        <button type="button" role="tab" id="ls-tab-setup" aria-controls="ls-panel" aria-selected={tab === 'setup'} className="crm-tab" onClick={() => openTab('setup')}>
          <ListChecks size={15} aria-hidden /> Set up tracking{links.data && <span className={`ls-tab-n${left ? ' is-warn' : ' is-ok'}`}>{doable.length - left} of {doable.length}</span>}
        </button>
      </div>

      <div id="ls-panel" role="tabpanel" aria-labelledby={`ls-tab-${tab}`} className="ls-panel">
        {tab === 'overview' && <>
          <div className="ls-period" style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <div className="crm-chips" role="group" aria-label="Period">
              {PERIODS.map((p) => <button key={p.d} type="button" className="crm-chip" aria-pressed={days === p.d} onClick={() => setDays(p.d)}>{p.l}</button>)}
            </div>
            {progressKey && <button type="button" className="crm-btn is-secondary is-sm" aria-pressed={showProgress} onClick={() => setShowProgress(!showProgress)}>{showProgress ? 'Hide team progress' : 'Team progress'}</button>}
          </div>
          {showProgress && progressKey && <LeadProgress period={{ key: progressKey }} />}

          {report.error && <ErrorBox message={report.error} onRetry={report.reload} />}
          {!r ? <Skeleton h={140} /> : (
            <section className="crm-card" aria-labelledby="ls-funnel-h">
              <h2 id="ls-funnel-h" className="crm-h2">From lead to patient</h2>
              <div className="ls-funnel">
                <div className="is-first"><span>Leads</span><strong>{r.total.leads}</strong><small>people who got in touch</small></div>
                <div><span>Contacted</span><strong>{r.total.contacted}</strong><small>{pct(r.total.contacted, r.total.leads)}% of leads</small></div>
                <div><span>Appointment</span><strong>{r.total.appointment}</strong><small>{pct(r.total.appointment, r.total.contacted)}% of contacted</small></div>
                <div><span>Came</span><strong>{r.total.came}</strong><small>{pct(r.total.came, r.total.leads)}% of leads</small></div>
                <div><span>Admitted</span><strong>{r.total.admitted}</strong><small>{pct(r.total.admitted, r.total.came)}% of those who came</small></div>
              </div>
            </section>
          )}

          {r && r.unknown > 0 && (
            <section className="ls-blindbar" aria-labelledby="ls-blind-top-h">
              <div>
                <h2 id="ls-blind-top-h">{r.unknownShare}% of leads have no known source</h2>
                <p>{r.unknown} of {r.total.leads} wrote without a code, so nothing says where they came from. Tracked links on your bio, page buttons, posts and posters fix this.</p>
              </div>
              {left > 0
                ? <button type="button" className="crm-btn is-secondary" onClick={() => openTab('setup')}>Fix it: {left} {left === 1 ? 'step' : 'steps'} left</button>
                : <button type="button" className="crm-btn is-secondary" onClick={() => openTab('links')}>See content and links</button>}
            </section>
          )}

          {r?.googleAds && (r.googleAds.spend > 0 || r.googleAds.leads > 0) && (
            <section className="crm-card ls-gads">
              <h2 className="crm-h2">Google Ads</h2>
              <p className="ls-gads-line">
                <span><strong>{r.googleAds.currency === 'INR' ? rupees(r.googleAds.spend) : `${r.googleAds.spend.toLocaleString('en-IN')} ${r.googleAds.currency}`}</strong> spent</span>
                <span><strong>{r.googleAds.leads}</strong> leads{r.googleAds.perLead != null && <> · {rupees(r.googleAds.perLead)} each</>}</span>
                <span><strong>{r.googleAds.came}</strong> came to the hospital{r.googleAds.perPatient != null ? <> · <strong>{rupees(r.googleAds.perPatient)}</strong> per patient</> : null}</span>
                <span><strong>{r.googleAds.admitted}</strong> admitted</span>
              </p>
              <p className="crm-sub" style={{ margin: 0 }}>
                Spend is what Google Ads charged in this period; leads are enquiries from a Google ad click.
                {r.googleAds.sendsToAds ? ' Arrivals are sent back to Google Ads every morning, so Google learns which ads bring patients.' : ' Turn on “Tell Google Ads which clicks became patients” in Google → Setup so Google can learn which ads bring patients.'}
              </p>
            </section>
          )}

          {r && (
            <div className="ls-two">
              <SourceBars rows={r.bySource} />
              {r.weeks.some((w) => w.total) ? (
                <section className="crm-card" aria-labelledby="ls-weeks-h">
                  <h2 id="ls-weeks-h" className="crm-h2">Leads each week</h2>
                  <div className="ls-weeks" role="img" aria-label={`Leads per week for the last 12 weeks: ${r.weeks.map((w) => w.total).join(', ')}`}>
                    {(() => {
                      const max = Math.max(...r.weeks.map((w) => w.total), 1);
                      return r.weeks.map((w) => (
                        <div key={w.week} className="ls-week" title={`Week of ${weekFmt.format(new Date(w.week))}: ${w.total} leads, ${w.came} came`}>
                          <span className="ls-week-n">{w.total || ''}</span>
                          <span className="ls-week-bar" style={{ height: `${(w.total / max) * 100}%` }}>
                            <span className="ls-week-came" style={{ height: `${w.total ? (w.came / w.total) * 100 : 0}%` }} />
                          </span>
                          <span className="ls-week-l">{weekFmt.format(new Date(w.week))}</span>
                        </div>
                      ));
                    })()}
                  </div>
                  <p className="ls-legend"><span className="ls-dot is-all" /> Leads <span className="ls-dot is-came" /> Came to the hospital</p>
                </section>
              ) : (
                <section className="crm-card"><h2 className="crm-h2">Leads each week</h2><p className="crm-sub">No leads in the last 12 weeks yet.</p></section>
              )}
            </div>
          )}

          <ContentReport days={days} />

          {r && <Funnel title="Ads, forms and website campaigns" rows={r.campaigns} kindCol empty="Nothing in this period. Meta lead forms, Click-to-WhatsApp ads and website campaigns show here." />}
          {r && <Funnel title="Partners who brought leads" rows={r.byPartner} kindCol empty="Nothing in this period. Partners with their own QR code show here." />}
        </>}

        {tab === 'links' && (
          links.error ? <ErrorBox message={links.error} onRetry={links.reload} />
            : !links.data ? <Skeleton h={320} />
            : <LinksTab data={links.data} editable={editable} selected={selected} onSelect={(id) => openTab('links', id)} copy={copy} onQr={showQr}
                onEdit={setEditing} onToggle={(l) => void toggle(l)} onAdd={() => setAdding({ start: null })} />
        )}

        {tab === 'setup' && (
          links.error ? <ErrorBox message={links.error} onRetry={links.reload} />
            : !links.data ? <Skeleton h={320} />
            : <SetupTab items={items} editable={editable} onAdd={(start) => setAdding({ start })} />
        )}
      </div>

      {adding && links.data && (
        <AddSource channels={links.data.channels} start={adding.start} copy={copy} onQr={showQr}
          onClose={() => { setAdding(null); void links.reload(); void report.reload(); }}
          onAdded={(id) => { void links.reload(); if (tab === 'links') openTab('links', id); }} />
      )}
      {editing && links.data && (
        <LinkEditor link={editing} channels={links.data.channels} onClose={() => setEditing(null)}
          onSaved={(m) => { setEditing(null); showToast(m); void links.reload(); void report.reload(); }} />
      )}
      {qr && <QrPosterModal info={qr} onClose={() => setQr(null)} intro={<>Print this where the {qr.title.toLowerCase()} is. Anyone who scans it lands in WhatsApp with the code <strong>{qr.sub?.replace('Code ', '')}</strong> already typed.</>} />}
      {toast}
      {copyBox}
    </main>
  );
}

/** Leads by how they reached the hospital, with how many came. */
function SourceBars({ rows }: { rows: Row[] }) {
  const max = Math.max(...rows.map((x) => x.leads), 1);
  return (
    <section className="crm-card" aria-labelledby="ls-where-h">
      <div className="ls-where-head"><h2 id="ls-where-h" className="crm-h2">Where leads came from</h2><span className="crm-sub">Leads · came</span></div>
      {rows.length === 0 ? <p className="crm-sub">No leads in this period.</p> : (
        <ul className="ls-where">
          {rows.map((x) => (
            <li key={x.key}>
              <span className="ls-where-l">{x.label}</span>
              <span className="ls-where-t" aria-hidden="true"><span style={{ width: `${(x.leads / max) * 100}%` }}><span style={{ width: `${pct(x.came, x.leads)}%` }} /></span></span>
              <span className="ls-where-n"><strong>{x.leads}</strong> · {x.came}</span>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/** Leads → contacted → appointment → came, for each row. */
function Funnel({ title, rows, empty, kindCol }: { title: string; rows: Row[]; empty?: string; kindCol?: boolean }) {
  const max = Math.max(...rows.map((x) => x.leads), 1);
  return (
    <section className="crm-card is-flush">
      <div className="crm-card-head"><h2 className="crm-h2">{title}</h2></div>
      {rows.length === 0 ? <Empty title={empty ?? 'Nothing yet'} /> : (
        <div className="crm-table-wrap">
          <table className="crm-table" style={{ minWidth: 720 }}>
            <thead><tr><th>{kindCol ? 'Name' : 'Source'}</th><th>Leads</th><th className="num">Contacted</th><th className="num">Appointment</th><th className="num">Came</th><th className="num">Came / leads</th></tr></thead>
            <tbody>
              {rows.map((x) => (
                <tr key={x.key + x.label}>
                  <td><div className="crm-cell-main">{x.label}</div>{kindCol && x.key && <div className="crm-cell-sub">{x.key}</div>}</td>
                  <td><span className="ls-bar"><span style={{ width: `${(x.leads / max) * 100}%` }} /><em>{x.leads}</em></span></td>
                  <td className="num">{x.contacted}</td>
                  <td className="num">{x.appointment}</td>
                  <td className="num"><strong>{x.came}</strong></td>
                  <td className="num">{pct(x.came, x.leads)}%</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

function LinkEditor({ link, channels, onClose, onSaved }: { link: LinkItem | null; channels: { code: string; label: string }[]; onClose: () => void; onSaved: (m: string) => void }) {
  const [name, setName] = useState(link?.name ?? '');
  const [channel, setChannel] = useState(link?.channel ?? 'instagram');
  const [code, setCode] = useState('');
  const [hoardingId, setHoardingId] = useState(link?.hoardingId ?? '');
  const [cost, setCost] = useState(link?.cost ? String(link.cost) : '');
  const [note, setNote] = useState(link?.note ?? '');
  const [kind, setKind] = useState(link?.kind ?? 'reel');
  const [topicId, setTopicId] = useState(link?.topicId ?? '');
  const [publishedOn, setPublishedOn] = useState(link?.publishedOn ?? '');
  const [mediaId, setMediaId] = useState(link?.mediaId ?? '');
  const [adId, setAdId] = useState(link?.adId ?? '');
  const [broadcastId, setBroadcastId] = useState(link?.broadcastId ?? '');
  const [pagePath, setPagePath] = useState(link?.pagePath ?? '');
  const topics = useLoader(() => crm.get<{ topics: { id: string; name: string }[] }>('/api/v1/keywords/opportunities?all=true').then((x) => x.topics).catch(() => [] as { id: string; name: string }[]));
  const broadcasts = useLoader(() => (kind === 'template' ? crm.get<{ id: string; title: string; sentAt?: string | null }[]>('/api/v1/broadcasts').catch(() => []) : Promise.resolve([])), [kind]);
  const social = ['reel', 'post', 'story', 'video'].includes(kind);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const hoardings = useLoader(() => (channel === 'hoarding' ? crm.get<Hoarding[]>('/api/v1/lead-sources/hoardings') : Promise.resolve([] as Hoarding[])), [channel]);
  const ideas = useMemo(() => ({
    instagram: ['Instagram bio', 'Instagram story link'], facebook: ['Facebook page button', 'Facebook post'], youtube: ['YouTube description'],
    print: ['Dainik Jagran ad', 'Prabhat Khabar ad'], pamphlet: ['Pamphlet at camps', 'Chemist counter leaflet'], poster: ['Auto-rickshaw poster', 'Wall painting'],
  } as Record<string, string[]>)[channel] ?? [], [channel]);

  const pickHoarding = (id: string) => {
    setHoardingId(id);
    const h = hoardings.data?.find((x) => x.id === id);
    if (h && !name.trim()) setName(`Hoarding · ${h.place}`);
    if (h?.rent && !cost) setCost(String(Math.round(h.rent)));
  };
  const save = async () => {
    setBusy(true); setError(null);
    const body = {
      name, channel, hoardingId: channel === 'hoarding' && hoardingId ? hoardingId : '00000000-0000-0000-0000-000000000000', cost: cost ? Number(cost) : 0, note,
      kind, ...(topicId ? { topicId } : { clearTopic: true }), publishedOn: publishedOn || null,
      mediaId: social ? mediaId : '', adId: social || kind === 'ad' ? adId : '', pagePath: kind === 'page' ? pagePath : '',
      ...(kind === 'template' && broadcastId ? { broadcastId } : { clearBroadcast: true }),
      ...(link ? {} : { code: code || null }),
    };
    try {
      if (link) await crm.put(`/api/v1/lead-sources/links/${link.id}`, body);
      else await crm.post('/api/v1/lead-sources/links', body);
      onSaved(link ? 'Saved.' : 'Added. Copy its caption line or links before you publish.');
    } catch (e) { setError(friendlyError(e)); setBusy(false); }
  };

  return (
    <Modal title={link ? `Edit ${link.name}` : 'Add content or a link'} onClose={onClose}
      actions={<>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button>
        <button type="button" className="crm-btn" disabled={busy || name.trim().length < 2} onClick={() => void save()}>{busy ? 'Saving…' : link ? 'Save' : 'Add'}</button>
      </>}>
      <div className="ls-form">
        <label className="crm-field">What is it?
          <select className="crm-select" value={kind} onChange={(e) => setKind(e.target.value)}>
            {KINDS.map((k) => <option key={k.key} value={k.key}>{k.label}</option>)}
          </select>
        </label>
        <label className="crm-field">Where is it?
          <select className="crm-select" value={channel} onChange={(e) => setChannel(e.target.value)}>
            {channels.map((c) => <option key={c.code} value={c.code}>{c.label}</option>)}
          </select>
        </label>
        {channel === 'hoarding' && (
          <label className="crm-field"><span><Signpost size={14} aria-hidden /> Which hoarding</span>
            <select className="crm-select" value={hoardingId} onChange={(e) => pickHoarding(e.target.value)}>
              <option value="">{hoardings.data?.length ? 'Pick one from your Hoardings list…' : 'No hoardings added yet'}</option>
              {hoardings.data?.map((h) => <option key={h.id} value={h.id}>{h.place}{h.block ? ` · ${h.block}` : ''}</option>)}
            </select>
          </label>
        )}
        <label className="crm-field">Name
          <input className="crm-input" value={name} onChange={(e) => setName(e.target.value)} maxLength={80} placeholder="e.g. Instagram bio" />
          {ideas.length > 0 && !name && <span className="crm-chips">{ideas.map((i) => <button key={i} type="button" className="crm-chip is-soft" onClick={() => setName(i)}>{i}</button>)}</span>}
        </label>
        <div className="ls-form-row">
          <label className="crm-field">Topic (optional)
            <select className="crm-select" value={topicId} onChange={(e) => setTopicId(e.target.value)}>
              <option value="">None</option>
              {topics.data?.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
            </select>
          </label>
          {kind !== 'place' && <label className="crm-field">Goes out on<input className="crm-input" type="date" value={publishedOn} onChange={(e) => setPublishedOn(e.target.value)} /></label>}
        </div>
        {social && (
          <label className="crm-field">Instagram or Facebook post link (optional)
            <input className="crm-input" value={mediaId} onChange={(e) => setMediaId(e.target.value.trim())} inputMode="url" placeholder="Paste the post’s link after it is published" />
          </label>
        )}
        {(social || kind === 'ad') && (
          <label className="crm-field">Meta ad ID, if it runs as an ad
            <input className="crm-input" value={adId} onChange={(e) => setAdId(e.target.value.replace(/\D/g, ''))} inputMode="numeric" placeholder="Ads Manager → the ad → ID" />
            <span className="crm-sub" style={{ fontWeight: 400, fontSize: 12 }}>Click-to-WhatsApp messages and lead forms from this ad are then credited here, even without the code.</span>
          </label>
        )}
        {kind === 'template' && (
          <label className="crm-field">Broadcast (optional)
            <select className="crm-select" value={broadcastId} onChange={(e) => setBroadcastId(e.target.value)}>
              <option value="">Not sent yet</option>
              {broadcasts.data?.map((b) => <option key={b.id} value={b.id}>{b.title}</option>)}
            </select>
            <span className="crm-sub" style={{ fontWeight: 400, fontSize: 12 }}>Replies within 7 days of it count here.</span>
          </label>
        )}
        {kind === 'page' && (
          <label className="crm-field">Page address
            <input className="crm-input" value={pagePath} onChange={(e) => setPagePath(e.target.value)} placeholder="/blog/pathri-ka-ilaj" />
            <span className="crm-sub" style={{ fontWeight: 400, fontSize: 12 }}>Enquiries sent from this page count here.</span>
          </label>
        )}
        {!link && (
          <label className="crm-field">Code (optional)
            <input className="crm-input" value={code} onChange={(e) => setCode(e.target.value.toUpperCase().replace(/[^A-Z0-9-]/g, ''))} maxLength={16} placeholder="Made for you, e.g. RL-STONE-01 or IG-BIO" />
            <span className="crm-sub" style={{ fontWeight: 400, fontSize: 12 }}>Shown in the message as “Ref: CODE”. It can&apos;t be changed later, because printed QR codes carry it.</span>
          </label>
        )}
        <label className="crm-field">What it cost, in rupees (optional)
          <input className="crm-input" value={cost} onChange={(e) => setCost(e.target.value.replace(/\D/g, ''))} inputMode="numeric" placeholder="e.g. 15000 for the hoarding's rent" />
          <span className="crm-sub" style={{ fontWeight: 400, fontSize: 12 }}>Used for cost per lead and per patient.</span>
        </label>
        <label className="crm-field">Note (optional)
          <input className="crm-input" value={note} onChange={(e) => setNote(e.target.value)} maxLength={300} placeholder="e.g. put up 1 Dec, 3 months" />
        </label>
      </div>
      {error && <div className="crm-error" role="alert">{error}</div>}
    </Modal>
  );
}
