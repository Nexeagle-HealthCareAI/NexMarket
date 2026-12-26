'use client';

import { useEffect, useState } from 'react';
import Link from 'next/link';
import { FolderKanban, Plus } from 'lucide-react';
import { crm } from '@/lib/sync/api-client';
import { rupees } from '@/components/crm/ui';
import { errText } from '@/components/crm/spend/shared';

import { t as tx, useLang } from '@/lib/i18n';
export interface CampProject {
  id: string; name: string; color: string; status: string; budget?: number | null; received: number; spent: number; otherCamps: number; usedForCost: boolean;
}
interface ProjectLite { id: string; name: string; status: string }

/**
 * The camp's money in Marketing spend. Linked: the project, what it received and spent, and whether its spending is this
 * camp's cost. Not linked: put it in a project, or make a project for it in one go.
 */
export function CampMoney({ campId, campTitle, campDate, campBudget, project, canEdit, onChanged, toast }: {
  campId: string; campTitle: string; campDate: string; campBudget: number; project?: CampProject | null; canEdit: boolean; onChanged: () => void; toast: (m: string) => void;
}) {
  useLang();
  const [projects, setProjects] = useState<ProjectLite[] | null>(null);
  const [pick, setPick] = useState('');
  const [busy, setBusy] = useState(false);
  useEffect(() => {
    if (project || !canEdit) return;
    // People without Marketing spend access just don't see the linking box.
    crm.get<ProjectLite[]>('/api/v1/spend/projects').then((p) => setProjects(p.filter((x) => x.status === 'active'))).catch(() => setProjects(null));
  }, [project, canEdit]);

  const run = async (f: () => Promise<unknown>, msg: string) => {
    setBusy(true);
    try { await f(); toast(msg); onChanged(); } catch (e) { toast(errText(e)); } finally { setBusy(false); }
  };
  const link = () => run(() => crm.post(`/api/v1/spend/projects/${pick}/camps`, { campIds: [campId] }), 'Camp put in the project. Its spending is counted there.');
  const make = () => run(() => crm.post('/api/v1/spend/projects', {
    name: campTitle.slice(0, 80), startDate: campDate, endDate: campDate, budget: campBudget > 0 ? campBudget : null, campIds: [campId],
  }), 'Project made for this camp. Add its money in Marketing spend → Projects.');

  if (project) {
    const left = project.budget != null ? project.budget - project.spent : null;
    return (
      <section className="crm-card cm-box" style={{ ['--pc' as string]: project.color }} aria-label={tx("Camp money")}>
        <FolderKanban size={20} aria-hidden className="cm-ico" />
        <div className="cm-main">
          <span className="cm-kicker">{tx("Money kept in Marketing spend")}</span>
          <Link className="cm-name" href={`/admin/spend?project=${project.id}`}>{project.name}</Link>
          <span className="crm-sub">
            {project.usedForCost ? tx("Its spending is this camp’s cost (used for the cost per person here).")
              : project.otherCamps > 0 ? tx("Shared with {a} other camp{b}; the camp’s own “Spent” is used for its cost.", { a: project.otherCamps, b: project.otherCamps === 1 ? '' : 's' }) : tx("Nothing spent in it yet.")}
          </span>
        </div>
        <dl className="cm-nums">
          <div><dt>{tx("Received")}</dt><dd>{rupees(project.received)}</dd></div>
          <div><dt>{tx("Spent")}</dt><dd>{rupees(project.spent)}</dd></div>
          {left != null && <div><dt>{tx("Budget left")}</dt><dd className={left < 0 ? 'is-bad' : ''}>{left < 0 ? `${rupees(-left)} over` : rupees(left)}</dd></div>}
        </dl>
        <Link className="crm-btn is-secondary is-sm" href={`/admin/spend?project=${project.id}`}>{tx("Open project")}</Link>
      </section>
    );
  }
  if (!canEdit || projects == null) return null;
  return (
    <section className="crm-card cm-box is-empty" aria-label={tx("Camp money")}>
      <FolderKanban size={20} aria-hidden className="cm-ico" />
      <div className="cm-main">
        <span className="cm-kicker">{tx("Money for this camp")}</span>
        <span className="crm-sub">{tx("Keep its spending in a Marketing spend project, so money in, expenses and bills sit beside the patients it brought.")}</span>
      </div>
      <div className="cm-acts">
        {projects.length > 0 && <>
          <label className="crm-sr" htmlFor="cm-pick">{tx("Project")}</label>
          <select id="cm-pick" className="crm-select" value={pick} onChange={(e) => setPick(e.target.value)}>
            <option value="">{tx("Put it in a project…")}</option>
            {projects.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
          </select>
          {pick && <button type="button" className="crm-btn is-sm" disabled={busy} onClick={() => void link()}>{tx("Link")}</button>}
        </>}
        <button type="button" className="crm-btn is-secondary is-sm" disabled={busy} onClick={() => void make()}><Plus size={14} aria-hidden />{" "}{tx("Make a project for it")}</button>
      </div>
    </section>
  );
}
