'use client';

import { useMemo, useState } from 'react';
import { Check, Copy, QrCode } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError, Modal, useLoader } from '@/components/crm/ui';
import { SOCIAL_KINDS, usesOf, type Hoarding, type LinkItem, type LinksRes } from './shared';

interface Choice { key: string; label: string; hint: string; kind: string; channel: string; name: string; kinds?: string[]; channels?: string[] }

/** What people pick first: where the link will be seen. Each sets the kind and channel, and a name to start from. */
const CHOICES: Choice[] = [
  { key: 'igbio', label: 'Instagram bio', hint: 'The link in your profile', kind: 'place', channel: 'instagram', name: 'Instagram bio' },
  { key: 'social', label: 'Reel, post or story', hint: 'One for each piece of content', kind: 'reel', channel: 'instagram', name: '', kinds: ['reel', 'post', 'story', 'video'], channels: ['instagram', 'facebook', 'youtube'] },
  { key: 'fbpage', label: 'Facebook page button', hint: 'The WhatsApp button on your page', kind: 'place', channel: 'facebook', name: 'Facebook page button' },
  { key: 'ad', label: 'Ad', hint: 'Meta or Google ad', kind: 'ad', channel: 'facebook', name: '', channels: ['facebook', 'instagram', 'google', 'youtube'] },
  { key: 'broadcast', label: 'WhatsApp broadcast', hint: 'Replies within 7 days count', kind: 'template', channel: 'other', name: '' },
  { key: 'page', label: 'Website page', hint: 'A page or blog post', kind: 'page', channel: 'website', name: '' },
  { key: 'gbp', label: 'Google Business Profile', hint: 'Chat and website on Google', kind: 'place', channel: 'google', name: 'Google Business Profile' },
  { key: 'poster', label: 'Poster or pamphlet', hint: 'Printed, with a QR code', kind: 'poster', channel: 'poster', name: '', channels: ['poster', 'pamphlet'] },
  { key: 'place', label: 'Hoarding, newspaper, radio', hint: 'A place you pay for', kind: 'place', channel: 'hoarding', name: '', channels: ['hoarding', 'print', 'radio', 'other'] },
];
const KIND_LABEL: Record<string, string> = { reel: 'Reel', post: 'Post', story: 'Story', video: 'Video' };

/**
 * Adding a source in three steps: where people will see it, the few details that matter, and then its links with
 * where to paste each one, so nothing is added without being put to use.
 */
export function AddSource({ channels, start, onClose, onAdded, copy, onQr }: {
  channels: { code: string; label: string }[]; start?: string | null; onClose: () => void; onAdded: (id: string) => void;
  copy: (text: string, what: string) => Promise<void>; onQr: (l: LinkItem) => void;
}) {
  // Opened from a setup step, it starts on that step's details.
  const first = CHOICES.find((c) => c.key === start) ?? CHOICES[0];
  const [step, setStep] = useState<1 | 2 | 3>(start && first.key === start ? 2 : 1);
  const [choice, setChoice] = useState<Choice>(first);
  const [name, setName] = useState(first.name);
  const [kind, setKind] = useState(first.kind);
  const [channel, setChannel] = useState(first.channel);
  const [code, setCode] = useState('');
  const [publishedOn, setPublishedOn] = useState('');
  const [topicId, setTopicId] = useState('');
  const [cost, setCost] = useState('');
  const [note, setNote] = useState('');
  const [mediaId, setMediaId] = useState('');
  const [adId, setAdId] = useState('');
  const [broadcastId, setBroadcastId] = useState('');
  const [pagePath, setPagePath] = useState('');
  const [hoardingId, setHoardingId] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [added, setAdded] = useState<LinkItem | null>(null);

  const topics = useLoader(() => (step === 2 ? crm.get<{ topics: { id: string; name: string }[] }>('/api/v1/keywords/opportunities?all=true').then((x) => x.topics).catch(() => []) : Promise.resolve([] as { id: string; name: string }[])), [step]);
  const broadcasts = useLoader(() => (kind === 'template' ? crm.get<{ id: string; title: string }[]>('/api/v1/broadcasts').catch(() => []) : Promise.resolve([])), [kind]);
  const hoardings = useLoader(() => (channel === 'hoarding' ? crm.get<Hoarding[]>('/api/v1/lead-sources/hoardings').catch(() => []) : Promise.resolve([] as Hoarding[])), [channel]);
  const social = SOCIAL_KINDS.includes(kind);
  const channelLabel = (c: string) => channels.find((x) => x.code === c)?.label ?? c;
  const namePlaceholder = useMemo(() => ({
    social: 'e.g. Kidney stone reel, 2 Dec', ad: 'e.g. Urology OPD ad, December', broadcast: 'e.g. Free camp invite, Kadwa', page: 'e.g. Pathri ka ilaj blog',
    poster: 'e.g. Camp poster, Kadwa', place: 'e.g. Hoarding at Purnia bus stand',
  } as Record<string, string>)[choice.key] ?? 'Name', [choice.key]);

  const pick = (c: Choice) => { setChoice(c); setKind(c.kind); setChannel(c.channel); setName(c.name); };
  const pickHoarding = (id: string) => {
    setHoardingId(id);
    const h = hoardings.data?.find((x) => x.id === id);
    if (h && !name.trim()) setName(`Hoarding · ${h.place}`);
    if (h?.rent && !cost) setCost(String(Math.round(h.rent)));
  };

  const save = async () => {
    setBusy(true); setError(null);
    const body = {
      name: name.trim(), channel, kind, code: code || null, note, cost: cost ? Number(cost) : 0,
      hoardingId: channel === 'hoarding' && hoardingId ? hoardingId : '00000000-0000-0000-0000-000000000000',
      ...(topicId ? { topicId } : { clearTopic: true }), publishedOn: kind === 'place' ? null : publishedOn || null,
      mediaId: social ? mediaId : '', adId: social || kind === 'ad' ? adId : '', pagePath: kind === 'page' ? pagePath : '',
      ...(kind === 'template' && broadcastId ? { broadcastId } : { clearBroadcast: true }),
    };
    try {
      const r = await crm.post<{ id: string; code: string }>('/api/v1/lead-sources/links', body);
      const list = await crm.get<LinksRes>('/api/v1/lead-sources/links');
      setAdded(list.items.find((x) => x.id === r.id) ?? null);
      setStep(3);
      onAdded(r.id);
    } catch (e) { setError(friendlyError(e)); }
    setBusy(false);
  };

  const reset = () => { setStep(1); setAdded(null); setCode(''); setNote(''); setCost(''); setMediaId(''); setAdId(''); setPagePath(''); setBroadcastId(''); setHoardingId(''); setPublishedOn(''); setTopicId(''); pick(CHOICES[0]); };
  const stepName = step === 1 ? 'Where people will see it' : step === 2 ? 'Details' : 'Your links';

  return (
    <Modal title="Add a source" onClose={onClose} wide
      actions={step === 1 ? <>
        <button type="button" className="crm-btn is-secondary" onClick={onClose}>Cancel</button>
        <button type="button" className="crm-btn" onClick={() => setStep(2)}>Next</button>
      </> : step === 2 ? <>
        <button type="button" className="crm-btn is-secondary" onClick={() => setStep(1)}>Back</button>
        <button type="button" className="crm-btn" disabled={busy || name.trim().length < 2} onClick={() => void save()}>{busy ? 'Adding…' : 'Add it'}</button>
      </> : <>
        <button type="button" className="crm-btn is-secondary" onClick={reset}>Add another</button>
        <button type="button" className="crm-btn" onClick={onClose}>Done</button>
      </>}>
      <div className="lsa">
        <p className="lsa-step">Step {step} of 3 · {stepName}</p>
        <div className="lsa-bars" aria-hidden="true">{[1, 2, 3].map((n) => <span key={n} className={n <= step ? 'is-on' : ''} />)}</div>

        {step === 1 && (
          <div className="lsa-tiles" role="radiogroup" aria-label="Where people will see it">
            {CHOICES.map((c) => (
              <button key={c.key} type="button" role="radio" aria-checked={choice.key === c.key} className="lsa-tile" onClick={() => pick(c)} onDoubleClick={() => { pick(c); setStep(2); }}>
                <strong>{c.label}</strong><small>{c.hint}</small>
              </button>
            ))}
          </div>
        )}

        {step === 2 && (
          <div className="ls-form">
            {(choice.kinds || choice.channels) && (
              <div className="ls-form-row">
                {choice.kinds && (
                  <label className="crm-field">What is it?
                    <select className="crm-select" value={kind} onChange={(e) => setKind(e.target.value)}>
                      {choice.kinds.map((k) => <option key={k} value={k}>{KIND_LABEL[k] ?? k}</option>)}
                    </select>
                  </label>
                )}
                {choice.channels && (
                  <label className="crm-field">Where?
                    <select className="crm-select" value={channel} onChange={(e) => setChannel(e.target.value)}>
                      {choice.channels.map((c) => <option key={c} value={c}>{channelLabel(c)}</option>)}
                    </select>
                  </label>
                )}
              </div>
            )}
            {channel === 'hoarding' && (
              <label className="crm-field">Which hoarding
                <select className="crm-select" value={hoardingId} onChange={(e) => pickHoarding(e.target.value)}>
                  <option value="">{hoardings.data?.length ? 'Pick one from your Hoardings list…' : 'No hoardings added yet'}</option>
                  {hoardings.data?.map((h) => <option key={h.id} value={h.id}>{h.place}{h.block ? ` · ${h.block}` : ''}</option>)}
                </select>
              </label>
            )}
            <label className="crm-field">Name
              <input className="crm-input" value={name} onChange={(e) => setName(e.target.value)} maxLength={80} placeholder={namePlaceholder} autoFocus />
            </label>
            <div className="ls-form-row">
              <label className="crm-field">Code (optional)
                <input className="crm-input" value={code} onChange={(e) => setCode(e.target.value.toUpperCase().replace(/[^A-Z0-9-]/g, ''))} maxLength={16} placeholder="Made for you" />
                <span className="crm-sub lsa-help">Shown in the message as “Ref: CODE”. It can&apos;t change once printed.</span>
              </label>
              {kind !== 'place' && <label className="crm-field">Goes out on<input className="crm-input" type="date" value={publishedOn} onChange={(e) => setPublishedOn(e.target.value)} /></label>}
            </div>
            <div className="ls-form-row">
              <label className="crm-field">Topic or department (optional)
                <select className="crm-select" value={topicId} onChange={(e) => setTopicId(e.target.value)}>
                  <option value="">None</option>
                  {topics.data?.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
                </select>
              </label>
              <label className="crm-field">What it cost, ₹ (optional)
                <input className="crm-input" value={cost} onChange={(e) => setCost(e.target.value.replace(/\D/g, ''))} inputMode="numeric" placeholder="e.g. 15000" />
              </label>
            </div>
            {kind === 'page' && (
              <label className="crm-field">Page address
                <input className="crm-input" value={pagePath} onChange={(e) => setPagePath(e.target.value)} placeholder="/blog/pathri-ka-ilaj" />
                <span className="crm-sub lsa-help">Enquiries sent from this page count here.</span>
              </label>
            )}
            {kind === 'template' && (
              <label className="crm-field">Broadcast (optional)
                <select className="crm-select" value={broadcastId} onChange={(e) => setBroadcastId(e.target.value)}>
                  <option value="">Not sent yet</option>
                  {broadcasts.data?.map((b) => <option key={b.id} value={b.id}>{b.title}</option>)}
                </select>
                <span className="crm-sub lsa-help">Replies within 7 days of it count here.</span>
              </label>
            )}
            {(social || kind === 'ad') && (
              <details className="lsa-more" open={kind === 'ad'}>
                <summary>More: post ID and Meta ad ID</summary>
                <div className="ls-form">
                  {social && (
                    <label className="crm-field">Instagram or Facebook post link
                      <input className="crm-input" value={mediaId} onChange={(e) => setMediaId(e.target.value.trim())} inputMode="url" placeholder="Paste the post’s link after it is published" />
                      <span className="crm-sub lsa-help">Ties its views, reach and saves to the leads it brings. Not needed when the caption carries the code.</span>
                    </label>
                  )}
                  <label className="crm-field">Meta ad ID, if it runs as an ad
                    <input className="crm-input" value={adId} onChange={(e) => setAdId(e.target.value.replace(/\D/g, ''))} inputMode="numeric" placeholder="Ads Manager → the ad → ID" />
                    <span className="crm-sub lsa-help">Click-to-WhatsApp messages and lead forms from this ad are then credited even without the code.</span>
                  </label>
                </div>
              </details>
            )}
            <label className="crm-field">Note (optional)
              <input className="crm-input" value={note} onChange={(e) => setNote(e.target.value)} maxLength={300} placeholder="e.g. put up 1 Dec, 3 months" />
            </label>
            {error && <div className="crm-error" role="alert">{error}</div>}
          </div>
        )}

        {step === 3 && (
          <div className="lsa-done">
            <p className="lsa-ok"><Check size={18} aria-hidden /> {added?.name ?? name} added{added ? <> with code <code className="ls-code">{added.code}</code></> : null}</p>
            {added ? <>
              <h3>Now put it where people will see it</h3>
              {usesOf(added).length === 0 ? <span className="crm-sub">Add the WhatsApp number in WhatsApp → Account setup to get its links.</span> : usesOf(added).map((u) => (
                <div key={u.key} className="lsw-use">
                  <span><strong>{u.label}</strong><small>{u.hint}</small></span>
                  {u.qr
                    ? <button type="button" className="crm-btn is-secondary is-sm" onClick={() => onQr(added)}><QrCode size={14} aria-hidden /> Open</button>
                    : <button type="button" className="crm-btn is-sm" onClick={() => void copy(u.value!, u.label)}><Copy size={14} aria-hidden /> Copy</button>}
                </div>
              ))}
              {kind === 'template' && <p className="crm-sub" style={{ margin: 0 }}>For a broadcast there is nothing to paste: replies to it are credited on their own.</p>}
              <p className="crm-sub" style={{ margin: 0 }}>Then test it: open the WhatsApp link on your phone and send the message. It shows in Leads inbox as “Came from: {added.name}”.</p>
            </> : <p className="crm-sub">Find it under Content and links.</p>}
          </div>
        )}
      </div>
    </Modal>
  );
}
