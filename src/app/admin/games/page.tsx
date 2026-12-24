'use client';

import { Suspense } from 'react';
import { useRouter, useSearchParams } from 'next/navigation';
import { canEdit as canEditPage, useAccess } from '@/lib/crm/access';
import { PageHead, Skeleton } from '@/components/crm/ui';
import { GamesList } from '@/components/crm/games/GamesList';
import { GameEditor } from '@/components/crm/games/GameEditor';
import { GameResults } from '@/components/crm/games/GameResults';
import '@/components/crm/games/games.css';

export default function GamesPageWrap() {
  return <Suspense fallback={<main className="crm-page"><Skeleton h={480} /></main>}><GamesPage /></Suspense>;
}

/** QR health games: make one, have the doctor check it, print a QR code per place and see who played. */
function GamesPage() {
  const params = useSearchParams();
  const router = useRouter();
  const { access } = useAccess();
  const editable = canEditPage(access, 'camps');
  const id = params.get('id');
  const view = params.get('view') === 'results' ? 'results' : 'edit';
  const open = (gameId: string | null, v: 'edit' | 'results' = 'edit') =>
    router.push(gameId ? `/admin/games?id=${gameId}&view=${v}` : '/admin/games', { scroll: true });

  return (
    <main className="crm-page">
      {!id && <PageHead title="QR health games" sub="Short health quizzes people play after scanning a poster or banner. No sign-in, no names or numbers kept; a player becomes a lead only by messaging on WhatsApp." />}
      {!id && <GamesList editable={editable} onOpen={open} />}
      {id && view === 'edit' && <GameEditor key={id} id={id} editable={editable} onBack={() => open(null)} onResults={() => open(id, 'results')} />}
      {id && view === 'results' && <GameResults key={id} id={id} onBack={() => open(null)} onEdit={() => open(id, 'edit')} />}
    </main>
  );
}
