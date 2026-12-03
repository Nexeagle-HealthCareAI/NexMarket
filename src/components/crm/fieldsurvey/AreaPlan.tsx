'use client';

import { useEffect, useState } from 'react';
import { Circle, Hand, MapPinned, Pencil, Square, Trash2, Undo2, X } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { friendlyError } from '@/components/crm/ui';
import { areaKm2, type Ring } from './geo';
import type { Person } from './shared';

/** The office's cover plan for an area. "due" is a covered area whose cover-again date has come. */
export type Plan = 'next' | 'planned' | 'covered' | 'due';
export const PLAN_COLOR: Record<Plan | 'none', string> = { next: '#d9822b', planned: '#0a72d6', covered: '#0b6b4a', due: '#b42318', none: '#8a94a6' };
export const PLAN_LABEL: Record<Plan | 'none', string> = { next: 'Cover next', planned: 'Planned', covered: 'Covered', due: 'Due again', none: 'No plan' };
export const PLANS: (Plan | 'none')[] = ['next', 'due', 'planned', 'covered', 'none'];

export type DrawTool = 'hand' | 'rect' | 'circle' | 'pick';
export const DRAW_TOOLS: { key: DrawTool; label: string; icon: typeof Hand }[] = [
  { key: 'hand', label: 'By hand', icon: Hand },
  { key: 'rect', label: 'Rectangle', icon: Square },
  { key: 'circle', label: 'Circle', icon: Circle },
  { key: 'pick', label: 'Panchayats', icon: MapPinned },
];

let peopleCache: Person[] | null = null;
/** Everyone who can be given an area (fetched once per page). */
export function usePeople() {
  const [people, setPeople] = useState<Person[]>(peopleCache ?? []);
  useEffect(() => {
    if (peopleCache) return;
    let live = true;
    crm.get<{ people: Person[] }>('/api/v1/field-surveys/defaults').then((d) => { peopleCache = d.people; if (live) setPeople(d.people); }).catch(() => undefined);
    return () => { live = false; };
  }, []);
  return people;
}

/** A short list of people with tick boxes and a search, for giving an area to people. */
export function PeoplePick({ people, value, onChange }: { people: Person[]; value: string[]; onChange: (v: string[]) => void }) {
  const [q, setQ] = useState('');
  const s = q.trim().toLowerCase();
  const list = people.filter((p) => value.includes(p.agentId) || !s || p.name.toLowerCase().includes(s) || (p.block ?? '').toLowerCase().includes(s));
  return (
    <div className="ap-people">
      <input className="crm-input" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Find a person" aria-label="Find a person" />
      <ul>
        {list.slice(0, 40).map((p) => {
          const on = value.includes(p.agentId);
          return (
            <li key={p.agentId}>
              <label className={on ? 'is-on' : undefined}>
                <input type="checkbox" checked={on} onChange={() => onChange(on ? value.filter((x) => x !== p.agentId) : [...value, p.agentId])} />
                <span>{p.name}<small>{p.block ? ` · ${p.block}` : ''}{p.openAreas ? ` · ${p.openAreas} open` : ''}</small></span>
              </label>
            </li>
          );
        })}
        {list.length === 0 && <li className="crm-sub">Nobody matches.</li>}
      </ul>
    </div>
  );
}

interface Form { title: string; plan: Plan | 'none'; coveredOn: string; nextCoverOn: string; dueDate: string; note: string; instructions: string; people: string[] }
const blank = (): Form => ({ title: '', plan: 'next', coveredOn: '', nextCoverOn: '', dueDate: '', note: '', instructions: '', people: [] });
const today = () => new Date(Date.now() + 5.5 * 3600000).toISOString().slice(0, 10);

/**
 * Drawing areas straight on the map: the tools, and the details of the area just drawn (name, cover plan, who goes,
 * by when, a note), saved one after another. When `editTitle` is set it is changing the outline of an existing area.
 */
export function DrawPanel({ ring, tool, onTool, radiusKm, onRadius, rectStarted, picked, note, onUndo, onClear, onClose, onSaved, editId, editTitle, toast }: {
  ring: Ring; tool: DrawTool; onTool: (t: DrawTool) => void; radiusKm: number; onRadius: (r: number) => void; rectStarted: boolean; picked: number;
  note: string | null; onUndo: () => void; onClear: () => void; onClose: () => void; onSaved: (id: string, another: boolean) => void;
  editId: string | null; editTitle: string | null; toast: (m: string) => void;
}) {
  const people = usePeople();
  const [f, setF] = useState<Form>(blank);
  const [busy, setBusy] = useState(false);
  const [drawn, setDrawn] = useState<string[]>([]);
  const set = (p: Partial<Form>) => setF((x) => ({ ...x, ...p }));
  const ok = ring.length >= 3 && (editId != null || f.title.trim().length > 0);

  const hint = tool === 'hand' ? (ring.length === 0 ? 'Click the map to place corners. Drag a corner to move it; a small dot between corners adds one.' : ring.length < 3 ? `Corner ${ring.length} placed. Keep clicking.` : `${ring.length} corners, ${areaKm2(ring).toFixed(1)} km²`)
    : tool === 'rect' ? (rectStarted ? 'Now click the opposite corner.' : 'Click one corner, then the opposite corner.')
    : tool === 'circle' ? 'Pick how far around, then click the middle.'
    : picked ? `${picked} panchayat${picked === 1 ? '' : 's'} picked. Click more, or click one again to take it out.` : 'Click panchayats on the map; the area becomes their outer border.';

  const save = async (another: boolean) => {
    setBusy(true);
    try {
      if (editId) {
        await crm.put(`/api/v1/field-surveys/${editId}/plan`, { area: ring });
        toast(`New outline saved for ${editTitle}.`);
        onSaved(editId, false);
        return;
      }
      const r = await crm.post<{ id: string; status: string }>('/api/v1/field-surveys/quick', {
        title: f.title.trim(), area: ring, coverState: f.plan === 'none' ? null : f.plan === 'due' ? 'covered' : f.plan,
        coveredOn: f.plan === 'covered' && f.coveredOn ? f.coveredOn : null, nextCoverOn: f.nextCoverOn || null, dueDate: f.dueDate || null,
        note: f.note, instructions: f.instructions, assignees: f.people,
      });
      toast(r.status === 'active' ? `${f.title.trim()} saved and sent to ${f.people.length} ${f.people.length === 1 ? 'person' : 'people'}.` : `${f.title.trim()} saved.`);
      setDrawn((d) => [...d, f.title.trim()]);
      // Keep the plan and people for the next one: areas drawn together are often alike.
      setF((x) => ({ ...blank(), plan: x.plan, people: x.people, dueDate: x.dueDate, nextCoverOn: x.nextCoverOn }));
      onSaved(r.id, another);
    } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };

  return (
    <div className="ap-draw" role="dialog" aria-label={editId ? `Change the outline of ${editTitle}` : 'Draw areas'}>
      <div className="ap-head">
        <h2 className="crm-h2">{editId ? `Change outline: ${editTitle}` : 'Draw areas'}</h2>
        <button type="button" className="crm-btn is-secondary is-sm" onClick={onClose} aria-label="Stop drawing"><X size={14} aria-hidden /></button>
      </div>
      <div className="ap-tools" role="group" aria-label="How to draw">
        {DRAW_TOOLS.map((t) => <button key={t.key} type="button" className="crm-chip" aria-pressed={tool === t.key} onClick={() => onTool(t.key)}><t.icon size={14} aria-hidden /> {t.label}</button>)}
      </div>
      {tool === 'circle' && (
        <label className="ap-row">How far around
          <select className="crm-select" value={radiusKm} onChange={(e) => onRadius(Number(e.target.value))}>
            {[0.5, 1, 2, 3, 5, 8, 10].map((r) => <option key={r} value={r}>{r} km</option>)}
          </select>
        </label>
      )}
      <p className="ap-hint" role="status">{note ?? hint}</p>
      <div className="ap-tools">
        <button type="button" className="crm-btn is-secondary is-sm" disabled={!ring.length} onClick={onUndo}><Undo2 size={14} aria-hidden /> Undo</button>
        <button type="button" className="crm-btn is-secondary is-sm" disabled={!ring.length} onClick={onClear}><Trash2 size={14} aria-hidden /> Clear shape</button>
      </div>

      {!editId && (
        <div className="ap-form">
          <label className="crm-field">Name<input className="crm-input" value={f.title} maxLength={120} onChange={(e) => set({ title: e.target.value })} placeholder="e.g. Belon east villages" /></label>
          <div className="ap-field">
            <span>Cover plan</span>
            <div className="crm-chips" role="radiogroup" aria-label="Cover plan">
              {(['next', 'planned', 'covered', 'none'] as const).map((p) => (
                <button key={p} type="button" role="radio" aria-checked={f.plan === p} className="crm-chip ap-plan" style={{ ['--c' as string]: PLAN_COLOR[p] }} onClick={() => set({ plan: p })}>
                  {p === 'covered' ? 'Covered already' : PLAN_LABEL[p]}
                </button>
              ))}
            </div>
          </div>
          {f.plan === 'covered' && <label className="crm-field">Covered on<input className="crm-input" type="date" max={today()} value={f.coveredOn} onChange={(e) => set({ coveredOn: e.target.value })} /></label>}
          <div className="ap-two">
            {f.plan !== 'covered' && <label className="crm-field">Finish by<input className="crm-input" type="date" value={f.dueDate} onChange={(e) => set({ dueDate: e.target.value })} /></label>}
            <label className="crm-field">Cover again on<input className="crm-input" type="date" value={f.nextCoverOn} onChange={(e) => set({ nextCoverOn: e.target.value })} /></label>
          </div>
          <label className="crm-field">Note <span className="crm-sub">(what is there, what to watch for)</span>
            <textarea className="crm-input" rows={2} maxLength={2000} value={f.note} onChange={(e) => set({ note: e.target.value })} placeholder="e.g. Weekly haat on Tuesday. Two chemists near the bus stand." />
          </label>
          {f.plan !== 'covered' && (
            <>
              <div className="ap-field"><span>Who goes <span className="crm-sub">· {f.people.length ? `${f.people.length} picked, it opens in their app` : 'nobody yet, saved as a draft'}</span></span>
                <PeoplePick people={people} value={f.people} onChange={(v) => set({ people: v })} />
              </div>
              {f.people.length > 0 && <label className="crm-field">What to do (shown in the app)<textarea className="crm-input" rows={2} maxLength={2000} value={f.instructions} onChange={(e) => set({ instructions: e.target.value })} placeholder="e.g. Walk every road, mark chowks and banner places with a photo." /></label>}
            </>
          )}
        </div>
      )}

      <div className="ap-foot">
        {editId ? (
          <button type="button" className="crm-btn" disabled={busy || ring.length < 3} onClick={() => void save(false)}>{busy ? 'Saving…' : 'Save the new outline'}</button>
        ) : (
          <>
            <button type="button" className="crm-btn" disabled={busy || !ok} onClick={() => void save(true)}>{busy ? 'Saving…' : 'Save and draw another'}</button>
            <button type="button" className="crm-btn is-secondary" disabled={busy || !ok} onClick={() => void save(false)}>Save and stop</button>
          </>
        )}
        {!ok && !editId && <span className="crm-sub">{ring.length < 3 ? 'Draw the shape first.' : 'Give it a name.'}</span>}
      </div>
      {drawn.length > 0 && <p className="crm-sub" style={{ margin: 0 }}>Saved now: {drawn.join(', ')}</p>}
    </div>
  );
}

export interface PlanArea {
  km: number; spots: number;
  id: string; title: string; state: string; plan?: Plan | null; coverage: number; coveredAt?: string | null; coveredBy?: string | null;
  nextCoverOn?: string | null; dueDate?: string | null; note?: string | null; people: { agentId: string; name: string }[];
}

/** On the area card: the cover plan with one-tap buttons, cover again on, finish by, note, and who goes, all changed in place. */
export function PlanBox({ a, toast, onChanged, onReshape, onDeleted }: { a: PlanArea; toast: (m: string) => void; onChanged: () => void; onReshape: () => void; onDeleted?: () => void }) {
  const people = usePeople();
  const [note, setNote] = useState(a.note ?? '');
  const [edit, setEdit] = useState(false);
  const [title, setTitle] = useState(a.title);
  const [who, setWho] = useState(a.people.map((p) => p.agentId));
  const [busy, setBusy] = useState(false);
  const plan: Plan | 'none' = a.plan ?? 'none';

  const put = async (body: Record<string, unknown>, done: string) => {
    setBusy(true);
    try { await crm.put(`/api/v1/field-surveys/${a.id}/plan`, body); toast(done); onChanged(); } catch (e) { toast(friendlyError(e)); } finally { setBusy(false); }
  };
  const day = (s?: string | null) => (s ? new Date(s.length === 10 ? `${s}T00:00:00` : s).toLocaleDateString('en-IN', { day: 'numeric', month: 'short', year: 'numeric' }) : '');

  return (
    <div className="ap-box">
      <div className="ap-box-top">
        <span className="ap-pill" style={{ ['--c' as string]: PLAN_COLOR[plan] }}>{PLAN_LABEL[plan]}</span>
        <span className="crm-sub">{plan === 'covered' || plan === 'due' ? `${a.coveredAt ? `Covered ${day(a.coveredAt)}` : 'Covered'}${a.coveredBy ? ` · marked by ${a.coveredBy}` : ''}` : ''}</span>
      </div>
      {plan !== 'covered' && a.coverage >= 80 && <span className="ap-tip">{a.coverage}% walked. Mark it covered?</span>}
      <div className="crm-chips" role="group" aria-label="Cover plan">
        <button type="button" className="crm-chip ap-plan" style={{ ['--c' as string]: PLAN_COLOR.covered }} aria-pressed={plan === 'covered'} disabled={busy}
          onClick={() => void put({ coverState: 'covered', close: true }, `${a.title} marked covered.`)}>{plan === 'due' ? 'Covered again' : 'Mark covered'}</button>
        <button type="button" className="crm-chip ap-plan" style={{ ['--c' as string]: PLAN_COLOR.next }} aria-pressed={plan === 'next'} disabled={busy}
          onClick={() => void put({ coverState: 'next' }, `${a.title}: cover next.`)}>Cover next</button>
        <button type="button" className="crm-chip ap-plan" style={{ ['--c' as string]: PLAN_COLOR.planned }} aria-pressed={plan === 'planned'} disabled={busy}
          onClick={() => void put({ coverState: 'planned' }, `${a.title}: planned.`)}>Planned</button>
        {plan !== 'none' && <button type="button" className="crm-chip" disabled={busy} onClick={() => void put({ coverState: 'none' }, `${a.title}: plan cleared.`)}>Clear</button>}
      </div>
      <div className="ap-two">
        <label className="crm-field">Cover again on
          <input className="crm-input" type="date" value={a.nextCoverOn ?? ''} disabled={busy}
            onChange={(e) => void put(e.target.value ? { nextCoverOn: e.target.value } : { clearNextCoverOn: true }, e.target.value ? `Cover again on ${day(e.target.value)}.` : 'Cover-again date cleared.')} />
        </label>
        <label className="crm-field">Finish by
          <input className="crm-input" type="date" value={a.dueDate ?? ''} disabled={busy}
            onChange={(e) => void put(e.target.value ? { dueDate: e.target.value } : { clearDueDate: true }, e.target.value ? `Finish by ${day(e.target.value)}.` : 'Finish-by date cleared.')} />
        </label>
      </div>
      <label className="crm-field">Note
        <textarea className="crm-input" rows={2} maxLength={2000} value={note} onChange={(e) => setNote(e.target.value)} placeholder="What is there, what to watch for" />
      </label>
      {note !== (a.note ?? '') && <button type="button" className="crm-btn is-sm" disabled={busy} onClick={() => void put({ note }, 'Note saved.')}>Save note</button>}

      {edit ? (
        <div className="ap-form">
          <label className="crm-field">Name<input className="crm-input" value={title} maxLength={120} onChange={(e) => setTitle(e.target.value)} /></label>
          <div className="ap-field"><span>Who goes</span><PeoplePick people={people} value={who} onChange={setWho} /></div>
          <div className="ap-tools">
            <button type="button" className="crm-btn is-sm" disabled={busy || !title.trim()} onClick={() => void put({ title, assignees: who }, 'Saved.').then(() => setEdit(false))}>Save</button>
            <button type="button" className="crm-btn is-secondary is-sm" onClick={() => { setEdit(false); setTitle(a.title); setWho(a.people.map((p) => p.agentId)); }}>Cancel</button>
          </div>
        </div>
      ) : (
        <div className="ap-tools">
          <button type="button" className="crm-btn is-secondary is-sm" onClick={() => setEdit(true)}><Pencil size={14} aria-hidden /> Name and people</button>
          <button type="button" className="crm-btn is-secondary is-sm" onClick={onReshape}>Change outline</button>
          {a.km === 0 && a.spots === 0 && (
            <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => {
              if (!window.confirm(`Delete ${a.title}? This can't be undone.`)) return;
              setBusy(true);
              crm.del(`/api/v1/field-surveys/${a.id}`).then(() => { toast(`${a.title} deleted.`); onDeleted?.(); onChanged(); }).catch((e) => toast(friendlyError(e))).finally(() => setBusy(false));
            }}><Trash2 size={14} aria-hidden /> Delete area</button>
          )}
        </div>
      )}
    </div>
  );
}
