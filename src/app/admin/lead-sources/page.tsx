'use client';

import { Suspense, useMemo, useState } from 'react';
import { useRouter, useSearchParams } from 'next/navigation';
import { BarChart3, Copy, Globe, Link2, Pause, Pencil, Play, Plus, QrCode, Signpost } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { canEdit, useAccess } from '@/lib/crm/access';
import { Empty, ErrorBox, friendlyError, Modal, PageHead, rupees, Skeleton, useCopy, useLoader, useToast } from '@/components/crm/ui';
import { QrPosterModal, type QrPosterInfo } from '@/components/crm/QrPoster';
import { ContentReport } from '@/components/crm/leadsources/ContentReport';

interface Row { key: string; label: string; leads: number; contacted: number; appointment: number; came: number; admitted: number; lost: number; cost?: number | null }
interface Report {
  days: number; total: Row; unknown: number; unknownShare: number;
  bySource: Row[]; byLink: Row[]; campaigns: Row[]; byPartner: Row[];
  weeks: { week: string; total: number; came: number }[];
  googleAds?: { spend: number; currency: string; leads: number; came: number; admitted: number; perLead?: number | null; perPatient?: number | null; sendsToAds: boolean } | null;
}
interface LinkItem {
  id: string; code: string; name: string; channel: string; hoardingId?: string | null; hoarding?: string | null; cost?: number | null; note?: string | null;
  isActive: boolean; createdAt: string; leads: number; came: number;
  kind: string; topicId?: string | null; topic?: string | null; ownerId?: string | null; publishedOn?: string | null;
  mediaId?: string | null; adId?: string | null; broadcastId?: string | null; pagePath?: string | null;
  links: { whatsapp: string | null; message: string; website: string | null; instagram?: string | null; messenger?: string | null; caption: string };
}
const KINDS: { key: string; label: string }[] = [
  { key: 'reel', label: 'Reel' }, { key: 'post', label: 'Post' }, { key: 'story', label: 'Story' }, { key: 'video', label: 'Video' },
  { key: 'ad', label: 'Ad' }, { key: 'template', label: 'WhatsApp template / broadcast' }, { key: 'page', label: 'Website page or blog' },
  { key: 'poster', label: 'Poster or pamphlet' }, { key: 'place', label: 'A place (bio, hoarding, newspaper…)' },
];
const KIND_SHORT: Record<string, string> = { reel: 'Reel', post: 'Post', story: 'Story', video: 'Video', ad: 'Ad', template: 'Template', page: 'Page', poster: 'Poster', place: 'Place' };
const KIND_FILTERS: { key: string; label: string; kinds: string[] }[] = [
  { key: 'all', label: 'All', kinds: [] }, { key: 'social', label: 'Reels, posts, stories', kinds: ['reel', 'post', 'story', 'video'] },
  { key: 'ad', label: 'Ads', kinds: ['ad'] }, { key: 'wa', label: 'WhatsApp', kinds: ['template'] }, { key: 'page', label: 'Website', kinds: ['page'] },
  { key: 'place', label: 'Places and print', kinds: ['place', 'poster'] },
];
interface LinksRes { connected: boolean; siteUrl?: string | null; channels: { code: string; label: string }[]; items: LinkItem[] }
interface Hoarding { id: string; place: string; block?: string | null; rent?: number | null; status: string }

const PERIODS = [{ d: 7, l: '7 days' }, { d: 30, l: '30 days' }, { d: 90, l: '3 months' }, { d: 365, l: '12 months' }, { d: 0, l: 'All time' }];
const pct = (a: number, b: number) => (b ? Math.round((100 * a) / b) : 0);
const weekFmt = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', timeZone: 'UTC' });

export default function LeadSourcesWrap() {
  return (
    <Suspense fallback={<main className="crm-page"><Skeleton h={420} /></main>}>
      <LeadSourcesPage />
    </Suspense>
  );
}

/** Where every lead came from, and how many of them came to the hospital. Tracked links close the gap for plain WhatsApp messages. */
function LeadSourcesPage() {
  const { access } = useAccess();
  const editable = canEdit(access, 'whatsapp') || canEdit(access, 'analytics');
  const [days, setDays] = useState(90);
  const [toast, showToast] = useToast();
  const report = useLoader(() => crm.get<Report>(`/api/v1/lead-sources/report?days=${days}`), [days]);
  const links = useLoader(() => crm.get<LinksRes>('/api/v1/lead-sources/links'));
  const [editing, setEditing] = useState<LinkItem | 'new' | null>(null);
  const [qr, setQr] = useState<QrPosterInfo | null>(null);
  const [kindFilter, setKindFilter] = useState('all');
  // Two tabs: the numbers in one place, and the content and links to manage in the other. The tab is kept in the
  // address (?tab=links) so it survives a reload and can be linked to.
  const router = useRouter();
  const tab: 'analytics' | 'links' = useSearchParams().get('tab') === 'links' ? 'links' : 'analytics';
  const openTab = (t: 'analytics' | 'links') => router.replace(t === 'links' ? '/admin/lead-sources?tab=links' : '/admin/lead-sources', { scroll: false });
  const linkCount = links.data?.items.filter((l) => l.isActive).length;

  const r = report.data;
  const [copyBox, copy] = useCopy(showToast);
  const toggle = async (l: LinkItem) => {
    try { await crm.put(`/api/v1/lead-sources/links/${l.id}`, { isActive: !l.isActive }); void links.reload(); showToast(l.isActive ? 'Paused. Old QR codes still credit leads to it.' : 'Active again.'); }
    catch (e) { showToast(friendlyError(e)); }
  };

  return (
    <main className="crm-page ls-page">
      <PageHead title="Lead sources" sub="Where every lead came from, and how many came to the hospital. Give each place you advertise its own tracked link or QR code." />

      <div className="crm-tabs ls-tabs" role="tablist" aria-label="Lead sources views">
        <button type="button" role="tab" id="ls-tab-analytics" aria-controls="ls-panel" aria-selected={tab === 'analytics'} className="crm-tab" onClick={() => openTab('analytics')}>
          <BarChart3 size={15} aria-hidden /> Analytics
        </button>
        <button type="button" role="tab" id="ls-tab-links" aria-controls="ls-panel" aria-selected={tab === 'links'} className="crm-tab" onClick={() => openTab('links')}>
          <Link2 size={15} aria-hidden /> Content and tracked links{linkCount != null && <span className="ls-tab-n">{linkCount}</span>}
        </button>
      </div>

      <div id="ls-panel" role="tabpanel" aria-labelledby={tab === 'links' ? 'ls-tab-links' : 'ls-tab-analytics'} className="ls-panel">
      {tab === 'analytics' && <>
      <div className="crm-chips" role="group" aria-label="Period">
        {PERIODS.map((p) => <button key={p.d} type="button" className="crm-chip" aria-pressed={days === p.d} onClick={() => setDays(p.d)}>{p.l}</button>)}
      </div>

      {report.error && <ErrorBox message={report.error} onRetry={report.reload} />}
      {!r ? <Skeleton h={120} /> : (
        <div className="ls-kpis">
          <div className="crm-card ls-kpi"><span>Leads</span><strong>{r.total.leads}</strong><small>{r.total.contacted} contacted</small></div>
          <div className="crm-card ls-kpi"><span>Came to the hospital</span><strong>{r.total.came}</strong><small>{pct(r.total.came, r.total.leads)}% of leads · {r.total.admitted} admitted</small></div>
          <div className={`crm-card ls-kpi${r.unknownShare >= 30 ? ' is-warn' : ''}`}><span>Source unknown</span><strong>{r.unknownShare}%</strong>
            <small>{r.unknown} wrote on WhatsApp with no code. <button type="button" className="ls-inline-link" onClick={() => openTab('links')}>Tracked links</button> shrink this.</small></div>
        </div>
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

      {r && r.weeks.some((w) => w.total) && (
        <section className="crm-card">
          <h2 className="crm-h2">Leads each week</h2>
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
      )}

      {r && <Funnel title="By source" rows={r.bySource} empty="No leads in this period." />}

      <ContentReport days={days} />

      {r && r.campaigns.length > 0 && <Funnel title="Ads, forms and website campaigns" rows={r.campaigns} kindCol />}
      {r && r.byPartner.length > 0 && <Funnel title="Partners who brought leads" rows={r.byPartner} kindCol />}
      </>}

      {tab === 'links' && <>
      <section className="crm-card is-flush">
        <div className="crm-card-head">
          <div>
            <h2 className="crm-h2">Content and tracked links</h2>
            <p className="crm-sub" style={{ margin: '4px 0 0' }}>Add every reel, post, story, ad, template, page and poster before it goes out, and every place you advertise. Each gets a code; its WhatsApp, Instagram, Messenger and website links carry it, so the lead is credited here. Leads and patients here are since each was added; Analytics shows them for a chosen period.</p>
          </div>
          {editable && <button type="button" className="crm-btn" onClick={() => setEditing('new')}><Plus size={16} aria-hidden /> Add content or a link</button>}
        </div>
        <div className="crm-chips ls-kinds" role="group" aria-label="Show">
          {KIND_FILTERS.map((f) => <button key={f.key} type="button" className="crm-chip" aria-pressed={kindFilter === f.key} onClick={() => setKindFilter(f.key)}>{f.label}</button>)}
        </div>
        {links.error && <div style={{ padding: '0 22px 16px' }}><ErrorBox message={links.error} onRetry={links.reload} /></div>}
        {!links.data ? <div style={{ padding: '0 22px 16px' }}><Skeleton h={120} /></div> : links.data.items.length === 0 ? (
          <Empty title="No tracked links yet"><span className="crm-sub">Start with your Instagram bio and Facebook page button, then one for each hoarding.</span></Empty>
        ) : (
          <div className="crm-table-wrap">
            <table className="crm-table" style={{ minWidth: 820 }}>
              <thead><tr><th>Content or place</th><th className="num">Leads</th><th className="num">Came</th><th className="num">Cost per lead</th><th className="num">Cost per patient</th><th>Use it</th></tr></thead>
              <tbody>
                {links.data.items.filter((l) => kindFilter === 'all' || KIND_FILTERS.find((f) => f.key === kindFilter)?.kinds.includes(l.kind)).map((l) => {
                  const ch = links.data!.channels.find((c) => c.code === l.channel)?.label ?? l.channel;
                  return (
                    <tr key={l.id} className={l.isActive ? '' : 'is-muted'}>
                      <td>
                        <div className="crm-cell-main">{l.name} {!l.isActive && <span className="ls-paused">paused</span>}</div>
                        <div className="crm-cell-sub"><span className={`ls-kind is-${l.kind}`}>{KIND_SHORT[l.kind] ?? l.kind}</span> <code className="ls-code">{l.code}</code> · {ch}{l.topic ? ` · ${l.topic}` : ''}{l.hoarding ? ` · ${l.hoarding}` : ''}{l.cost ? ` · ${rupees(l.cost)}` : ''}{l.adId ? ' · linked to an ad' : ''}</div>
                      </td>
                      <td className="num">{l.leads}</td>
                      <td className="num">{l.came}</td>
                      <td className="num">{l.cost && l.leads ? rupees(Math.round(l.cost / l.leads)) : '–'}</td>
                      <td className="num">{l.cost && l.came ? rupees(Math.round(l.cost / l.came)) : '–'}</td>
                      <td>
                        <span className="ls-actions">
                          {l.links.whatsapp ? <>
                            <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(l.links.whatsapp!, 'WhatsApp link')} title={l.links.whatsapp}><Copy size={14} aria-hidden /> WhatsApp link</button>
                            <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setQr({ title: l.name, sub: `Code ${l.code}`, waLink: l.links.whatsapp, message: l.links.message })}><QrCode size={14} aria-hidden /> QR poster</button>
                          </> : <span className="crm-sub">Add the WhatsApp number in WhatsApp → Account setup</span>}
                          {l.links.instagram && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(l.links.instagram!, 'Instagram DM link')} title={l.links.instagram}><Copy size={14} aria-hidden /> Instagram DM link</button>}
                          {l.links.messenger && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(l.links.messenger!, 'Messenger link')} title={l.links.messenger}><Copy size={14} aria-hidden /> Messenger link</button>}
                          {l.links.website && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(l.links.website!, 'Website link')} title={l.links.website}><Globe size={14} aria-hidden /> Website link</button>}
                          {l.kind !== 'place' && <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy(l.links.caption, 'Caption line')} title={l.links.caption}><Copy size={14} aria-hidden /> Caption line</button>}
                          {editable && <button type="button" className="crm-btn is-ghost is-sm" aria-label={`Edit ${l.name}`} onClick={() => setEditing(l)}><Pencil size={14} /></button>}
                          {editable && <button type="button" className="crm-btn is-ghost is-sm" aria-label={l.isActive ? `Pause ${l.name}` : `Restart ${l.name}`} onClick={() => void toggle(l)}>{l.isActive ? <Pause size={14} /> : <Play size={14} />}</button>}
                        </span>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}
        <p className="crm-sub ls-foot">
          <Link2 size={13} aria-hidden /> Caption line: end the reel or post caption with it (Hindi and English, with the code). WhatsApp link: for bios, stories and buttons. Instagram DM and Messenger links open a chat that tells NexMarket the code.
          QR poster: for print. Website link: opens the site with the code. An ad: add its Meta ad ID, and Click-to-WhatsApp messages and lead forms from it are credited here. Someone who deletes the typed code shows as “source unknown”.
        </p>
      </section>

      </>}
      </div>

      {editing && links.data && (
        <LinkEditor link={editing === 'new' ? null : editing} channels={links.data.channels} onClose={() => setEditing(null)}
          onSaved={(m) => { setEditing(null); showToast(m); void links.reload(); void report.reload(); }} />
      )}
      {qr && <QrPosterModal info={qr} onClose={() => setQr(null)} intro={<>Print this where the {qr.title.toLowerCase()} is. Anyone who scans it lands in WhatsApp with the code <strong>{qr.sub?.replace('Code ', '')}</strong> already typed.</>} />}
      {toast}
      {copyBox}
    </main>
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
          <label className="crm-field">Instagram or Facebook post ID (optional)
            <input className="crm-input" value={mediaId} onChange={(e) => setMediaId(e.target.value.replace(/[^\d_]/g, ''))} inputMode="numeric" placeholder="Add after it is published" />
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
