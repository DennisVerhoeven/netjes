import { Link, type Href } from 'netjes';

const group = '/app/[culture]/(world)';
export const pages = {
  '/app/[culture]/page.tsx': async () => ({default: () => <p>Root</p>}),
  '/app/[culture]/loading.tsx': async () => ({default: () => <p>Waiting root</p>}),
  [group + '/layout.tsx']: async () => ({default: ({children}: {children: React.ReactNode}) => <>
    <nav style={{height:100, overflow:'auto'}}>
      <div style={{height:90}} />
      <Link prefetch="none" href={'/store' as Href}>Store</Link>
      <Link prefetch="none" href={'/guide' as Href}>Guide</Link>
      <div style={{height:150}} />
    </nav>
    {children}
  </>}),
  ...Object.fromEntries(['home','store','guide'].flatMap(name => [
    [group + '/' + name + '/page.tsx', async () => ({default: () => <h1>{name}</h1>})],
    [group + '/' + name + '/loading.tsx', async () => ({default: () => <p>Waiting {name}</p>})],
  ])),
};
