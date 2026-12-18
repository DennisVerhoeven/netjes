import { definePage, Form, Link, useAction } from 'netjes';
import { pages, serverActions } from '../../generated/netjes.ts';

export default definePage(pages['/account'], function Account({ name, host, destination, note }) {
  const [state, action, pending] = useAction(serverActions['account.save']);
  const failed = state?.ok === false ? state : undefined;
  return (
    <>
      <h1>{name}’s parcels</h1>
      <Link prefetch="none" href="/account/details">Parcel details</Link>
      <Link reloadDocument href={`http://${host}/track.aspx?id=1`}>Track parcel to {destination}</Link>
      <Form action={action}>
        <label>Delivery note <input name="note" defaultValue={String(failed?.values?.['note'] ?? note)} /></label>
        {failed && <p role="alert">{failed.errors['note']?.[0]}</p>}
        <button disabled={pending}>Save note</button>
      </Form>
      <p>Saved note: {state?.ok ? state.result : note}</p>
    </>
  );
});
