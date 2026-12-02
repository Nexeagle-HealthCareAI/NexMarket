'use client';

import { MessageSquareWarning } from 'lucide-react';
import type { DateRangeValue } from '@/components/crm/DateRange';
import { place } from '@/lib/crm/access';
import { Breakdown, SourceTab, type Kpi } from './SourceTab';
import { GoogleSearch } from './GoogleSearch';
import { GoogleWebsite } from './GoogleWebsite';

type Props = { range: DateRangeValue; onTab: (t: string) => void; toast: (m: string) => void };

const v = (k: string) => (t: Record<string, number>) => (k in t ? t[k] : null);
const ratio = (a: string, b: string, times = 1) => (t: Record<string, number>) => (t[b] ? (t[a] / t[b]) * times : null);

const DEVICE: Record<string, string> = { mobile: 'Phone', desktop: 'Computer', tablet: 'Tablet', smart_tv: 'TV' };
const YT_SOURCE: Record<string, string> = {
  yt_search: 'YouTube search', related_video: 'Suggested videos', subscriber: 'Home page and subscriptions', ext_url: 'Other websites and apps',
  no_link_other: 'Direct or unknown', playlist: 'Playlists', yt_channel: 'The channel page', yt_other_page: 'Other YouTube pages', notification: 'Notifications',
  short: 'Shorts feed', end_screen: 'End screens', hashtags: 'Hashtags', sound_page: 'Sound pages', advertising: 'YouTube ads', annotation: 'Cards and annotations',
  campaign_card: 'Campaign cards', yt_playlist_page: 'Playlist pages', live_redirect: 'Live redirects', product_page: 'Product pages', shorts_content_links: 'Shorts links',
};
const titleCase = (s: string) => s.replace(/\b\w/g, (c) => c.toUpperCase());

/** Google Search → website (Search Console): clicks, times shown and position, the searches, the pages and the devices. */
export function SearchTab({ range, onTab }: Props) {
  const kpis: Kpi[] = [
    { key: 'clicks', label: 'Clicks to the website', of: v('clicks') },
    { key: 'impressions', label: 'Times shown in Google', of: v('impressions') },
    { key: 'ctr', label: 'Click rate', fmt: 'pct', of: ratio('clicks', 'impressions', 100) },
    { key: 'position', label: 'Average position', fmt: 'pos', lowerIsBetter: true, of: ratio('position_x_impr', 'impressions') },
  ];
  return (
    <SourceTab source="gsc" title="Google Search" kpis={kpis} range={range} onTab={onTab} lateNote="Google shows these 2–3 days late"
      setupHint="Pick the website in Google → Setup (Search Console) to see what people search before they click through.">
      <Breakdown source="gsc" dim="query" range={range} title="What people searched" keyLabel="Search term" search="Find a search term" take={20}
        sub="Position 1 is the top of Google's first page; 11 and beyond is page two. Terms shown a lot but rarely clicked, or on page two, are the ones a new page could win."
        cols={[{ key: 'clicks', label: 'Clicks' }, { key: 'impressions', label: 'Shown' }, { key: 'ctr', label: 'Click rate', fmt: 'pct' }, { key: 'position', label: 'Position', fmt: 'pos' }]} />
      <div className="gg-two">
        <Breakdown source="gsc" dim="page" range={range} title="Pages people landed on" keyLabel="Page" search="Find a page"
          cols={[{ key: 'clicks', label: 'Clicks' }, { key: 'impressions', label: 'Shown' }, { key: 'position', label: 'Position', fmt: 'pos' }]} />
        <Breakdown source="gsc" dim="device" range={range} title="Phone or computer" keyLabel="Device" nameOf={(k) => DEVICE[k] ?? titleCase(k)}
          cols={[{ key: 'clicks', label: 'Clicks' }, { key: 'impressions', label: 'Shown' }, { key: 'ctr', label: 'Click rate', fmt: 'pct' }]} />
      </div>
    </SourceTab>
  );
}

/** Website visits (Google Analytics 4): visits, visitors and key events, where they came from, pages, cities, devices and campaign links. */
export function WebsiteTab({ range, onTab, toast }: Props) {
  const kpis: Kpi[] = [
    { key: 'sessions', label: 'Visits', of: v('sessions') },
    { key: 'users', label: 'Visitors', of: v('users') },
    { key: 'new_users', label: 'New visitors', of: v('new_users') },
    { key: 'key_events', label: 'Key events (WhatsApp, calls, forms)', of: v('key_events') },
    { key: 'page_views', label: 'Pages viewed', of: v('page_views') },
  ];
  return (
    <SourceTab source="ga4" title="Website" kpis={kpis} range={range} onTab={onTab}
      setupHint="Pick the website's Google Analytics 4 property in Google → Setup to see visits here.">
      <div className="gg-two">
        <Breakdown source="ga4" dim="channel" range={range} title="Where visitors came from" keyLabel="Came from"
          sub="Organic Search is Google search; Organic Social is Facebook and Instagram; Direct is typed in or unknown."
          cols={[{ key: 'sessions', label: 'Visits' }, { key: 'users', label: 'Visitors' }, { key: 'key_events', label: 'Key events' }]} />
        <Breakdown source="ga4" dim="landing" range={range} title="Pages visits started on" keyLabel="Page" search="Find a page"
          cols={[{ key: 'sessions', label: 'Visits' }, { key: 'key_events', label: 'Key events' }]} />
      </div>
      <div className="gg-two">
        <Breakdown source="ga4" dim="city" range={range} title="Visitors' town or city" keyLabel="City" search="Find a town"
          sub="As Google estimates it from the internet connection, so small towns often show as the nearest city."
          cols={[{ key: 'sessions', label: 'Visits' }, { key: 'users', label: 'Visitors' }, { key: 'key_events', label: 'Key events' }]} />
        <Breakdown source="ga4" dim="device" range={range} title="Phone or computer" keyLabel="Device" nameOf={(k) => DEVICE[k] ?? titleCase(k)}
          cols={[{ key: 'sessions', label: 'Visits' }, { key: 'key_events', label: 'Key events' }]} />
      </div>
      <GoogleWebsite range={range} toast={toast} only="ga4" />
    </SourceTab>
  );
}

/** The Google listing on Search and Maps (Business Profile): calls, directions, website clicks, times shown, and the searches. */
export function ListingTab({ range, onTab }: Props) {
  const kpis: Kpi[] = [
    { key: 'calls', label: 'Calls', of: v('calls') },
    { key: 'directions', label: 'Direction requests', of: v('directions') },
    { key: 'website_clicks', label: 'Website clicks', of: v('website_clicks') },
    { key: 'messages', label: 'Chats started', of: v('messages') },
    { key: 'views_search', label: 'Shown in Google Search', of: v('views_search') },
    { key: 'views_maps', label: 'Shown in Google Maps', of: v('views_maps') },
  ];
  return (
    <SourceTab source="gbp" title="Google listing" kpis={kpis} range={range} onTab={onTab} lateNote="Google shows these 2–5 days late"
      setupHint={`Google is still approving the ${place()}'s Business Profile access (usually 7–10 working days). Once approved, pick the listing in Google → Setup.`}>
      <GoogleSearch range={range} only="listing" />
      <button type="button" className="gg-alert" onClick={() => onTab('reviews')}>
        <MessageSquareWarning size={18} aria-hidden /><span><strong>Reviews</strong> have their own tab: read them and reply from NexMarket →</span>
      </button>
    </SourceTab>
  );
}

/** YouTube: views, watch time, subscribers and engagement, and where the views came from. */
export function YoutubeTab({ range, onTab }: Props) {
  const kpis: Kpi[] = [
    { key: 'views', label: 'Views', of: v('views') },
    { key: 'watch_minutes', label: 'Watch time', fmt: 'mins', of: v('watch_minutes') },
    { key: 'subs', label: 'New subscribers', of: (t) => ('subscribers_gained' in t ? t.subscribers_gained - (t.subscribers_lost ?? 0) : null) },
    { key: 'likes', label: 'Likes', of: v('likes') },
    { key: 'comments', label: 'Comments', of: v('comments') },
    { key: 'shares', label: 'Shares', of: v('shares') },
  ];
  return (
    <SourceTab source="youtube" title="YouTube" kpis={kpis} range={range} onTab={onTab} lateNote="YouTube shows these 2–3 days late"
      setupHint="Pick the channel in Google → Setup. If it belongs to the doctor's own email, use “Sign in with the channel's Google account” there.">
      <Breakdown source="youtube" dim="traffic" range={range} title="Where the views came from" keyLabel="Found through" nameOf={(k) => YT_SOURCE[k] ?? titleCase(k.replace(/_/g, ' '))}
        sub="YouTube search means people searched for a topic; suggested videos means YouTube recommended yours next to others."
        cols={[{ key: 'views', label: 'Views' }, { key: 'watch_minutes', label: 'Watch time', fmt: 'mins' }]} />
    </SourceTab>
  );
}

/** Google Ads: spend, clicks, calls and conversions, each campaign against the leads and patients it brought, and the searches that showed the ads. */
export function AdsTab({ range, onTab, toast }: Props) {
  const kpis: Kpi[] = [
    { key: 'cost', label: 'Spend', fmt: 'money', of: v('cost') },
    { key: 'clicks', label: 'Clicks', of: v('clicks') },
    { key: 'cpc', label: 'Cost per click', fmt: 'money', lowerIsBetter: true, of: ratio('cost', 'clicks') },
    { key: 'phone_calls', label: 'Calls from ads', of: v('phone_calls') },
    { key: 'conversions', label: 'Conversions', of: v('conversions') },
    { key: 'impressions', label: 'Times shown', of: v('impressions') },
  ];
  return (
    <SourceTab source="google_ads" title="Google Ads" kpis={kpis} range={range} onTab={onTab}
      setupHint="Pick the Google Ads account in Google → Setup (the Google Cloud project needs Google Ads API access: Explorer or Basic).">
      <GoogleWebsite range={range} toast={toast} only="ads" />
      <Breakdown source="google_ads" dim="term" range={range} title="What people searched before an ad showed" keyLabel="Search term" search="Find a search term" take={20}
        sub="Words with spend but no leads are candidates for negative keywords; words that bring patients deserve their own ad group."
        cols={[{ key: 'cost', label: 'Spent', fmt: 'money' }, { key: 'clicks', label: 'Clicks' }, { key: 'impressions', label: 'Shown' }]} />
    </SourceTab>
  );
}
