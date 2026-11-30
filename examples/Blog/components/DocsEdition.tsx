import { useQuery } from '@tanstack/react-query';
import { useHref } from 'netjes';
import { EditionResponse, endpointUrl } from '../generated/netjes.ts';

/** Query key. The docs loader seeds `docs/edition` from C#, so keep the two in sync. */
export const editionKeys = {
  current: ['docs', 'edition'] as const,
};

async function fetchEdition(url: string): Promise<EditionResponse> {
  const response = await fetch(url);
  if (!response.ok) throw new Error(`Edition request failed with ${response.status}`);
  return EditionResponse.parse(await response.json());
}

/**
 * The edition of the docs, seeded by the page's loader, with Netjes's default stale time (a minute). A doc the service
 * worker kept shows the edition it was kept at, however long ago, and the query asks for the current one once the
 * connection is back, because a stored copy counts as old as it is.
 */
export function DocsEdition() {
  const url = useHref(endpointUrl('GET /api/docs/edition'));
  const edition = useQuery({ queryKey: editionKeys.current, queryFn: () => fetchEdition(url) });
  return <p className="mt-8 mb-0 text-sm text-muted">{edition.data ? `Edition ${edition.data.edition}` : null}</p>;
}
