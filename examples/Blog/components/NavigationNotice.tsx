import { useNavigation } from 'netjes';

/**
 * Says so when a navigation ended without a page while the page on screen stayed: no answer came (the server is down
 * or restarting, `status` is `null`), or an answer came that was no page (a proxy's 502 while the app restarts). The
 * page stays as it was, with what the reader typed (ADR 0071), and the next navigation clears the notice.
 */
export function NavigationNotice() {
  const navigation = useNavigation();
  if (navigation.state !== 'idle' || !navigation.error) return null;
  return (
    <p role="alert" className="mt-4 mb-0 rounded-card border border-line bg-surface px-4 py-2 text-[0.95rem] text-ink">
      {navigation.error.status === null
        ? 'The server could not be reached. You are still on this page.'
        : 'The server could not show that page. You are still on this page.'}
    </p>
  );
}
