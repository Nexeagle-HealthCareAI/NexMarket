'use client';

import { Check } from 'lucide-react';
import { PRINT_CHANNELS, type LinkItem } from './shared';

export interface SetupStep { key: string; title: string; text: string; done: boolean; doneText?: string; action?: 'add' | 'social' | 'soon' }

/** The one-time jobs that make most leads arrive with a known source, worked out from what has been added. */
export function setupSteps(items: LinkItem[]): SetupStep[] {
  const live = items.filter((l) => l.isActive);
  const find = (f: (l: LinkItem) => boolean) => live.find(f);
  const gbp = find((l) => l.channel === 'google' && l.kind === 'place');
  const ig = find((l) => l.channel === 'instagram' && l.kind === 'place');
  const fb = find((l) => l.channel === 'facebook' && l.kind === 'place');
  const web = find((l) => l.kind === 'page' || l.channel === 'website');
  const ad = find((l) => !!l.adId);
  const print = find((l) => l.kind === 'poster' || PRINT_CHANNELS.includes(l.channel));
  return [
    { key: 'gbp', title: 'Google Business Profile', text: 'Put its WhatsApp link in the profile, so people who find you on Google Maps are credited.', done: !!gbp, doneText: gbp && `Added as ${gbp.code}.`, action: 'add' },
    { key: 'igbio', title: 'Instagram bio', text: 'The link in your profile. Most Instagram enquiries start here.', done: !!ig, doneText: ig && `Added as ${ig.code}.`, action: 'add' },
    { key: 'fbpage', title: 'Facebook page button', text: 'The WhatsApp button on your page, carrying its own code.', done: !!fb, doneText: fb && `Added as ${fb.code}.`, action: 'add' },
    { key: 'page', title: 'Website WhatsApp button', text: 'Add your main pages, so visitors are credited to the page they wrote from.', done: !!web, doneText: web && `${web.name} added.`, action: 'add' },
    { key: 'ad', title: 'Ads linked', text: 'Add each Meta ad with its ad ID, so Click-to-WhatsApp messages and lead forms are credited without a code.', done: !!ad, doneText: ad && `${ad.name} is linked.`, action: 'add' },
    { key: 'poster', title: 'A QR code on every poster and hoarding', text: 'One code per place, so you can see which one pays for itself.', done: !!print, doneText: print && `${print.name} added. Add each new one before it goes up.`, action: 'add' },
    { key: 'ask', title: 'Ask callers and walk-ins', text: '“How did you hear about us?” for the call desk and reception, since calls and walk-ins carry no code.', done: false, action: 'soon' },
  ];
}

/** A checklist of the jobs above with progress. Each open job starts the add flow at the right tile. */
export function SetupTab({ items, editable, onAdd }: { items: LinkItem[]; editable: boolean; onAdd: (choice: string) => void }) {
  const steps = setupSteps(items);
  const doable = steps.filter((s) => s.action !== 'soon');
  const done = doable.filter((s) => s.done).length;
  return (
    <>
      <section className="crm-card lss-progress" aria-labelledby="lss-h">
        <div className="lss-progress-top">
          <h2 id="lss-h" className="crm-h2">Track every lead: {done} of {doable.length} done</h2>
          <span className="crm-sub">Do these once. After that, add each reel, ad and poster before it goes out.</span>
        </div>
        <div className="lss-bar" role="progressbar" aria-valuemin={0} aria-valuemax={doable.length} aria-valuenow={done} aria-label="Setup progress"><span style={{ width: `${(100 * done) / doable.length}%` }} /></div>
      </section>
      <div className="lss-grid">
        {steps.map((s) => (
          <article key={s.key} className={`crm-card lss-step${s.done ? ' is-done' : ''}`}>
            <div className="lss-step-top">
              <h3>{s.title}</h3>
              {s.done ? <span className="lss-pill is-done"><Check size={12} aria-hidden /> Done</span>
                : s.action === 'soon' ? <span className="lss-pill">Coming next</span>
                : <span className="lss-pill is-todo">To do</span>}
            </div>
            <p>{s.done && s.doneText ? s.doneText : s.text}</p>
            {!s.done && s.action === 'add' && editable && <button type="button" className="crm-btn is-sm" onClick={() => onAdd(s.key)}>Set it up</button>}
          </article>
        ))}
      </div>
    </>
  );
}
