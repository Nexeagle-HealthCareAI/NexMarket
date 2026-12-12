'use client';

import { useCallback, useEffect, useState } from 'react';
import { useRouter, useSearchParams } from 'next/navigation';
import { AlertTriangle, CheckCircle2, ChevronDown, Copy, Link2, LogIn, ShieldCheck, Unplug } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { ErrorBox, Pill, Skeleton, copyText, friendlyError } from '@/components/crm/ui';
import { place } from '@/lib/crm/access';
import { Secret, type SecretInfo } from './SocialSetup';
import { MARK } from './SocialPublish';

interface Status { connected: boolean; account?: string | null; expiresAt?: string | null; connectedAt?: string | null }
interface Data {
  x: { clientId?: string | null; clientSecret: SecretInfo; redirectUri: string; status: Status };
  linkedin: { clientId?: string | null; clientSecret: SecretInfo; version: string; redirectUri: string; orgId?: string | null; signedIn: boolean; renews: boolean; status: Status; postAs?: 'page' | 'person'; personName?: string | null };
  threads: { appId?: string | null; appSecret: SecretInfo; redirectUri: string; status: Status };
  telegram: { botToken: SecretInfo; chatId?: string | null; chatUsername?: string | null; status: Status };
}

const dayFmt = new Intl.DateTimeFormat('en-IN', { day: 'numeric', month: 'short', year: 'numeric', timeZone: 'Asia/Kolkata' });
const day = (iso?: string | null) => (iso ? dayFmt.format(new Date(iso)) : '');
const LABEL: Record<string, string> = { x: 'X', linkedin: 'LinkedIn', threads: 'Threads', telegram: 'Telegram' };

/**
 * Social → Setup → More platforms: connect X, LinkedIn and Threads (the hospital's own developer app on each, then a
 * sign-in) and a Telegram channel (a bot). Facebook, Instagram and Google Business Profile use the connections above
 * and in Google → Setup.
 */
export function SocialMorePlatforms({ toast }: { toast: (m: string) => void }) {
  const [data, setData] = useState<Data | null>(null);
  const [error, setError] = useState<string | null>(null);
  const params = useSearchParams();
  const router = useRouter();

  const load = useCallback(async () => {
    try { setData(await crm.get<Data>('/api/v1/settings/social-platforms')); setError(null); } catch (e) { setError(friendlyError(e)); }
  }, []);
  useEffect(() => { const t = setTimeout(() => void load(), 0); return () => clearTimeout(t); }, [load]);

  // Back from a platform's sign-in page.
  useEffect(() => {
    const p = params.get('platform');
    if (!p) return;
    const err = params.get('error');
    toast(err ? err : `${LABEL[p] ?? p} connected.`);
    router.replace('/admin/social?tab=setup', { scroll: false });
  }, [params, router, toast]);

  if (error && !data) return <ErrorBox message={error} onRetry={load} />;
  if (!data) return <Skeleton h={420} />;

  return (
    <section className="pm-page" aria-labelledby="pm-h">
      <div>
        <h2 id="pm-h" className="crm-h2">More platforms</h2>
        <p className="crm-sub">For Social → Publish. Each uses the {place()}&apos;s own developer app, so posts come from the {place()}&apos;s accounts and nothing goes through another company. Secrets are stored encrypted and never shown again. Quora, Reddit, Substack and ShareChat have no way for software to post, so Publish prepares those for a person.</p>
      </div>
      <div className="pm-cards">
        <OAuthCard platform="x" title="X (Twitter)" data={data.x} idLabel="OAuth 2.0 Client ID" secretLabel="OAuth 2.0 Client Secret" idKey="clientId" secretKey="clientSecret"
          onSaved={setData} toast={toast}
          steps={[
            <>At <a href="https://developer.x.com/en/portal/dashboard" target="_blank" rel="noreferrer">developer.x.com</a>, sign in with the {place()}&apos;s X account and create a Project with an App. X charges per post; add credit under Billing.</>,
            <>App → <em>User authentication settings</em> → Set up: permissions <strong>Read and write</strong>, type <strong>Web App, Automated App or Bot</strong>, the callback URL below, and the website as the Website URL.</>,
            <>App → <em>Keys and tokens</em> → OAuth 2.0 Client ID and Client Secret: paste them here and Save.</>,
            <>Press <strong>Connect</strong> and sign in with the {place()}&apos;s X account.</>,
          ]} />
        <OAuthCard platform="linkedin" title={data.linkedin.postAs === 'person' ? 'LinkedIn profile' : 'LinkedIn page'} data={data.linkedin} idLabel="Client ID" secretLabel="Primary Client Secret" idKey="clientId" secretKey="clientSecret"
          onSaved={setData} toast={toast}
          steps={data.linkedin.postAs === 'person' ? [
            <>At <a href="https://www.linkedin.com/developers/apps" target="_blank" rel="noreferrer">linkedin.com/developers</a>, create an app (it still has to be linked to a company page).</>,
            <>Products → add <strong>Share on LinkedIn</strong> and <strong>Sign In with LinkedIn using OpenID Connect</strong>. Both are granted straight away.</>,
            <>Auth → add the redirect URL below, then copy the Client ID and Primary Client Secret here and Save.</>,
            <>Press <strong>Connect</strong> and sign in as the person the posts come from (for Brand Studio, the doctor). LinkedIn asks to sign in again every 60 days.</>,
          ] : [
            <>At <a href="https://www.linkedin.com/developers/apps" target="_blank" rel="noreferrer">linkedin.com/developers</a>, create an app linked to the {place()}&apos;s LinkedIn page; a page admin confirms the link.</>,
            <>Products → request <strong>Community Management API</strong>. LinkedIn reviews it (a registered business is needed, and it can take a few weeks). Posting works only after approval.</>,
            <>Auth → add the redirect URL below, then copy the Client ID and Primary Client Secret here and Save.</>,
            <>Press <strong>Connect</strong> with an account that is an admin of the page, then pick the page. LinkedIn asks to sign in again every 60 days.</>,
          ]}>
          <LinkedInExtra data={data.linkedin} onSaved={setData} toast={toast} />
        </OAuthCard>
        <OAuthCard platform="threads" title="Threads" data={data.threads} idLabel="Threads app ID" secretLabel="Threads app secret" idKey="appId" secretKey="appSecret"
          onSaved={setData} toast={toast}
          steps={[
            <>At <a href="https://developers.facebook.com/apps" target="_blank" rel="noreferrer">developers.facebook.com</a>, open the same Meta app (or a new one) → <em>Use cases</em> → add <strong>Access the Threads API</strong> with <code>threads_basic</code> and <code>threads_content_publish</code>.</>,
            <>Use case → Settings: put the callback URL below in <em>Redirect callback URLs</em> (the uninstall and delete URLs can be the website). Copy the <strong>Threads</strong> app ID and secret (not the Facebook ones) here and Save.</>,
            <>Until Meta approves the app, add the {place()}&apos;s Threads profile under App roles → Threads testers, and accept it in Threads → Settings → Account → Website permissions.</>,
            <>Press <strong>Connect</strong>. The sign-in lasts 60 days and NexMarket renews it by itself.</>,
          ]} />
        <TelegramCard data={data.telegram} onSaved={setData} toast={toast} />
      </div>
    </section>
  );
}

function Head({ platform, title, status, renews }: { platform: string; title: string; status: Status; renews?: boolean }) {
  const m = MARK[platform];
  const [now] = useState(() => Date.now());
  const soon = status.expiresAt && !renews ? (new Date(status.expiresAt).getTime() - now) / 864e5 : null;
  return (
    <div className="pm-head">
      <span className="pb-mark" style={{ background: m.color }} aria-hidden>{m.short}</span>
      <div style={{ flex: 1, minWidth: 0 }}>
        <h3>{title}</h3>
        <span className="crm-sub">
          {status.connected ? <>{status.account ?? 'Connected'}{status.expiresAt ? ` · sign-in ${renews ? 'renews by itself' : `ends ${day(status.expiresAt)}`}` : ''}</> : 'Not connected'}
        </span>
      </div>
      {status.connected ? <Pill tone={soon != null && soon < 10 ? 'warn' : 'ok'} dot>{soon != null && soon < 10 ? 'Sign in again soon' : 'Connected'}</Pill> : <Pill tone="neutral">Off</Pill>}
    </div>
  );
}

function Guide({ steps }: { steps: React.ReactNode[] }) {
  return (
    <details className="wa-guide">
      <summary><ShieldCheck size={16} aria-hidden /> <strong>How to set it up</strong><ChevronDown size={16} aria-hidden className="wa-chev" /></summary>
      <ol>{steps.map((s, i) => <li key={i}>{s}</li>)}</ol>
    </details>
  );
}

function OAuthCard({ platform, title, data, idLabel, secretLabel, idKey, secretKey, steps, onSaved, toast, children }: {
  platform: 'x' | 'linkedin' | 'threads'; title: string; idLabel: string; secretLabel: string; idKey: 'clientId' | 'appId'; secretKey: 'clientSecret' | 'appSecret';
  data: { redirectUri: string; status: Status; clientId?: string | null; appId?: string | null; clientSecret?: SecretInfo; appSecret?: SecretInfo };
  steps: React.ReactNode[]; onSaved: (d: Data) => void; toast: (m: string) => void; children?: React.ReactNode;
}) {
  const savedId = (idKey === 'clientId' ? data.clientId : data.appId) ?? '';
  const secretInfo = (secretKey === 'clientSecret' ? data.clientSecret : data.appSecret)!;
  const [id, setId] = useState(savedId);
  const [secret, setSecret] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const dirty = id !== savedId || !!secret;
  const ready = !!savedId && secretInfo.set;

  const save = async () => {
    if (id !== savedId && data.status.connected && !window.confirm(`A different app signs ${title} out. Continue?`)) return;
    setBusy(true);
    try {
      const r = await crm.put<Data>(`/api/v1/settings/social-platforms/${platform}`, { [idKey]: id.trim(), ...(secret ? { [secretKey]: secret } : {}) });
      onSaved(r); setSecret(null); toast('Saved.');
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const connect = async () => {
    setBusy(true);
    try {
      const r = await crm.post<{ url: string }>(`/api/v1/settings/social-platforms/${platform}/connect`, { returnTo: window.location.origin });
      window.location.href = r.url;
    } catch (e) { toast(friendlyError(e)); setBusy(false); }
  };
  const disconnect = async () => {
    if (!window.confirm(`Stop posting to ${title} from NexMarket? Posts already up stay up.`)) return;
    setBusy(true);
    try { onSaved(await crm.post<Data>(`/api/v1/settings/social-platforms/${platform}/disconnect`, {})); toast('Disconnected.'); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const copy = async () => toast((await copyText(data.redirectUri)) ? 'Callback URL copied.' : 'Copy blocked by the browser. Select and copy it instead.');

  return (
    <article className="crm-card pm-card">
      <Head platform={platform} title={title} status={data.status} renews={platform === 'linkedin' ? (data as Data['linkedin']).renews : platform === 'threads'} />
      <Guide steps={steps} />
      <label className="wa-field">
        <span className="wa-label">Callback URL</span>
        <div className="wa-copy">
          <input className="crm-input" value={data.redirectUri} readOnly onFocus={(e) => e.target.select()} />
          <button type="button" className="crm-btn is-secondary is-sm" onClick={() => void copy()}><Copy size={15} aria-hidden /> Copy</button>
        </div>
      </label>
      <label className="wa-field">
        <span className="wa-label">{idLabel}</span>
        <input className="crm-input" value={id} onChange={(e) => setId(e.target.value.trim())} autoComplete="off" spellCheck={false} />
      </label>
      <Secret label={secretLabel} info={secretInfo} value={secret} onChange={setSecret} />
      {children}
      <div className="wa-actions">
        <button type="button" className="crm-btn is-secondary" disabled={busy || !dirty} onClick={() => void save()}>Save</button>
        <button type="button" className="crm-btn" disabled={busy || !ready || dirty} onClick={() => void connect()}><LogIn size={16} aria-hidden /> {data.status.connected ? 'Connect again' : 'Connect'}</button>
        {(data.status.connected || (platform === 'linkedin' && (data as Data['linkedin']).signedIn)) && (
          <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => void disconnect()}><Unplug size={16} aria-hidden /> Disconnect</button>
        )}
      </div>
    </article>
  );
}

function LinkedInExtra({ data, onSaved, toast }: { data: Data['linkedin']; onSaved: (d: Data) => void; toast: (m: string) => void }) {
  const [version, setVersion] = useState(data.version);
  const [pages, setPages] = useState<{ id: string; name: string }[] | null>(null);
  const [pageErr, setPageErr] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const list = async () => {
    setBusy(true);
    try { setPages((await crm.get<{ pages: { id: string; name: string }[] }>('/api/v1/settings/social-platforms/linkedin/pages')).pages); setPageErr(null); }
    catch (e) { setPageErr(friendlyError(e)); } finally { setBusy(false); }
  };
  const pick = async (orgId: string) => {
    setBusy(true);
    try { onSaved(await crm.put<Data>('/api/v1/settings/social-platforms/linkedin/page', { orgId })); toast('Page picked.'); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const setPostAs = async (postAs: 'page' | 'person') => {
    if (postAs === (data.postAs ?? 'page')) return;
    if (data.signedIn && !confirm('Changing this signs LinkedIn out. You then press Connect again. Go on?')) return;
    setBusy(true);
    try { onSaved(await crm.put<Data>('/api/v1/settings/social-platforms/linkedin', { postAs })); toast('Saved. Press Connect to sign in.'); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const saveVersion = async () => {
    setBusy(true);
    try { onSaved(await crm.put<Data>('/api/v1/settings/social-platforms/linkedin', { version })); toast('Saved.'); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <>
      <div className="wa-field" role="radiogroup" aria-label="Post as">
        <span className="wa-label">Post as</span>
        <label style={{ display: 'flex', gap: 8, alignItems: 'center', minHeight: 36 }}><input type="radio" name="li-post-as" checked={(data.postAs ?? 'page') === 'page'} disabled={busy} onChange={() => void setPostAs('page')} /> The {place()}&apos;s company page</label>
        <label style={{ display: 'flex', gap: 8, alignItems: 'center', minHeight: 36 }}><input type="radio" name="li-post-as" checked={data.postAs === 'person'} disabled={busy} onChange={() => void setPostAs('person')} /> One person&apos;s own profile (the doctor, for Brand Studio){data.postAs === 'person' && data.personName ? `: ${data.personName}` : ''}</label>
        <span className="wa-hint">A doctor&apos;s own profile reaches other doctors and patients who follow him; the company page needs LinkedIn&apos;s Community Management API approval.</span>
      </div>
      <label className="wa-field">
        <span className="wa-label">LinkedIn API version</span>
        <div className="wa-copy" style={{ maxWidth: 260 }}>
          <input className="crm-input" value={version} onChange={(e) => setVersion(e.target.value.trim())} inputMode="numeric" placeholder="202605" />
          <button type="button" className="crm-btn is-secondary is-sm" disabled={busy || version === data.version} onClick={() => void saveVersion()}>Save</button>
        </div>
        <span className="wa-hint">Year and month. LinkedIn keeps each version for about a year; if it says the version is no longer supported, put a newer month here.</span>
      </label>
      {data.signedIn && data.postAs !== 'person' && (
        <div className="wa-field">
          <span className="wa-label">Page</span>
          {pages ? (
            <select className="crm-select" value={data.orgId ?? ''} disabled={busy} onChange={(e) => e.target.value && void pick(e.target.value)}>
              <option value="">Pick the page</option>
              {pages.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
            </select>
          ) : (
            <button type="button" className="crm-btn is-secondary is-sm" style={{ alignSelf: 'flex-start' }} disabled={busy} onClick={() => void list()}>
              <Link2 size={15} aria-hidden /> {data.orgId ? `${data.status.account ?? 'Page picked'} · change` : 'List my pages'}
            </button>
          )}
          {pageErr && <span className="wa-err"><AlertTriangle size={14} aria-hidden /> {pageErr}</span>}
        </div>
      )}
    </>
  );
}

function TelegramCard({ data, onSaved, toast }: { data: Data['telegram']; onSaved: (d: Data) => void; toast: (m: string) => void }) {
  const [token, setToken] = useState<string | null>(null);
  const [chat, setChat] = useState(data.chatUsername ? `@${data.chatUsername}` : data.chatId ?? '');
  const [busy, setBusy] = useState(false);
  const save = async () => {
    setBusy(true);
    try { onSaved(await crm.put<Data>('/api/v1/settings/social-platforms/telegram', { chatId: chat.trim(), ...(token ? { botToken: token.trim() } : {}) })); setToken(null); toast('Telegram channel connected.'); }
    catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const disconnect = async () => {
    if (!window.confirm('Stop posting to the Telegram channel from NexMarket?')) return;
    setBusy(true);
    try { onSaved(await crm.post<Data>('/api/v1/settings/social-platforms/telegram/disconnect', {})); toast('Disconnected.'); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  return (
    <article className="crm-card pm-card">
      <Head platform="telegram" title="Telegram channel" status={data.status} />
      <Guide steps={[
        <>In Telegram, message <a href="https://t.me/BotFather" target="_blank" rel="noreferrer">@BotFather</a>, send <code>/newbot</code>, and copy the token it gives.</>,
        <>Open the {place()}&apos;s channel → Administrators → Add admin → the new bot, with <strong>Post messages</strong> allowed.</>,
        <>Paste the token and the channel (<code>@channelname</code> or its t.me link) and press <strong>Save and check</strong>.</>,
      ]} />
      <Secret label="Bot token" info={data.botToken} value={token} onChange={setToken} placeholder="123456789:AA…" />
      <label className="wa-field">
        <span className="wa-label">Channel</span>
        <input className="crm-input" value={chat} onChange={(e) => setChat(e.target.value)} placeholder="@glisanhealth" autoComplete="off" />
        {data.status.connected && <span className="wa-ok"><CheckCircle2 size={15} aria-hidden /> Posting to {data.status.account}{data.chatUsername ? ` (@${data.chatUsername})` : ''}</span>}
      </label>
      <div className="wa-actions">
        <button type="button" className="crm-btn" disabled={busy || (!token && !data.botToken.set) || !chat.trim()} onClick={() => void save()}>{busy ? 'Checking…' : 'Save and check'}</button>
        {data.status.connected && <button type="button" className="crm-btn is-secondary" disabled={busy} onClick={() => void disconnect()}><Unplug size={16} aria-hidden /> Disconnect</button>}
      </div>
    </article>
  );
}
