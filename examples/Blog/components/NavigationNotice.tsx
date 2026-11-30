import { useNavigation } from 'netjes';

/**
 * Says so when a navigation got no answer while the browser was online (the server is down or restarting). The page
 * stays as it was, with what the reader typed (ADR 0071), and the next navigation clears the notice.
 */
export function NavigationNotice() {
  const navigation = useNavigation();
  return navigation.state === 'idle' && navigation.error ? (
    <p role="alert" className="mt-4 mb-0 rounded-card border border-line bg-surface px-4 py-2 text-[0.95rem] text-ink">
      The server could not be reached. You are still on this page.
    </p>
  ) : null;
}
