'use client';

import { useEffect, useState } from 'react';
import { crm } from '@/lib/sync/api-client';
import { clearAccess } from '@/lib/crm/access';
import { useAgentStore } from '@/store/agent-store';

export interface ChainCentre { key: string; name: string; kinds?: string | null; town?: string | null; status: string; headOffice: boolean; current: boolean }
export interface ChainMe {
  chain: { id: string; name: string } | null;
  chainAdmin: boolean;
  canAddCentre: boolean;
  current: string;
  centres: ChainCentre[];
  kinds: { key: string; label: string }[];
  copyParts: { key: string; label: string }[];
}

let cached: ChainMe | null = null;
let inflight: Promise<ChainMe> | null = null;
const listeners = new Set<(c: ChainMe) => void>();

/** The signed-in person's chain and centres, shared by the switcher, the menu and the chain pages. */
export function loadChain(force = false): Promise<ChainMe> {
  if (cached && !force) return Promise.resolve(cached);
  if (!inflight) {
    inflight = crm.get<ChainMe>('/api/v1/chain/me')
      .then((c) => { cached = c; listeners.forEach((l) => l(c)); return c; })
      .finally(() => { inflight = null; });
  }
  return inflight;
}

export function useChain(): ChainMe | null {
  const [c, setC] = useState<ChainMe | null>(cached);
  useEffect(() => {
    listeners.add(setC);
    void loadChain().catch(() => undefined);
    return () => { listeners.delete(setC); };
  }, []);
  return c;
}

/** The everyday word for a centre's kind. */
export function kindLabel(kinds?: string | null): string {
  const k = (kinds ?? '').split(',')[0]?.trim();
  return ({ hospital: 'Hospital', clinic: 'Clinic', diagnostic: 'Diagnostic centre', lab: 'Pathology lab', pharmacy: 'Pharmacy', dialysis: 'Dialysis centre' } as Record<string, string>)[k] ?? 'Centre';
}

/**
 * Opens another centre of the chain: the server signs this person in there, then the page reloads so every screen,
 * cache and live connection belongs to the new centre.
 */
export async function switchCentre(to: string, path = '/admin/today'): Promise<void> {
  const deviceId = useAgentStore.getState().deviceId ?? undefined;
  const r = await crm.post<{ agentId: string; name: string; role: string; deviceId: string }>('/api/v1/chain/switch', { to, deviceId });
  useAgentStore.getState().setAuth({ agentId: r.agentId, name: r.name, role: r.role, deviceId: r.deviceId, profileCompleted: true });
  clearAccess();
  cached = null;
  window.location.assign(path);
}
