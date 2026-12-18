import { expect, it } from 'vitest';
import { canPushEarly } from '../src/router.tsx';

type Start = Parameters<typeof canPushEarly>[0];
type Entry = { site: string; start: Start; key: string | undefined; index: number };
type Tab = { entries: Entry[]; at: number };
const steps = ['append', 'away', 'replace', 'replace away', 'reload', 'back', 'forward', 'back two', 'forward two',
  'fragment', 'pushState', 'replaceState', 'router push', 'duplicate', 'restore', 'cached Back'];

function local(entries: Entry[], at: number) {
  let first = at;
  while (first && entries[first-1]!.site === entries[at]!.site) first--;
  return at-first;
}

function move(tab: Tab, step: string): Tab | undefined {
  let {at} = tab;
  const entries = tab.entries.slice();
  const old = entries[at]!;
  const delta = ({back:-1, forward:1, 'cached Back':-1, 'back two':-2, 'forward two':2} as Record<string,number>)[step];
  if (delta) {
    at += delta;
    if (!entries[at]) return;
    if (step === 'cached Back' || entries[at]!.start === old.start) return {entries,at};
  }
  const push = ['append','away','fragment','pushState','router push'].includes(step);
  if (push) {
    entries.splice(++at);
    if (at === 50) { entries.shift(); at--; }
  }
  const site = step.includes('away') ? 'other' : ['append','replace'].includes(step) ? 'app' : entries[at]?.site ?? old.site;
  const same = ['fragment','pushState','replaceState','router push'].includes(step);
  const index = same ? old.index + Number(push) : at;
  const saved = delta || ['reload','duplicate','restore'].includes(step) ? entries[at]?.key : undefined;
  const key = ['pushState','replaceState'].includes(step) ? undefined : 'page';
  const start: Start = same && step !== 'router push' ? old.start : {length:0};
  entries[at] = { site, key, start, index };
  if (start !== old.start) {
    const restored = delta || step === 'restore' || step === 'duplicate';
    Object.assign(start, {length:entries.length,index,local:local(entries,at),key:saved,
      type:step === 'router push' ? 'own' : restored ? 'back_forward' : step === 'reload' ? 'reload' : 'navigate',
      activation:restored ? 'traverse' : push ? 'push' : 'replace'});
  }
  return {entries,at};
}

it('never cuts off Forward, even when the next website is invisible', () => {
  let checked = 0, conservative = 0;
  for (const size of [1,2,49,50]) {
    const initial: Tab = {entries:Array.from({length:size}, (_,i) => ({
      site:i === size-1 ? 'app' : 'other', index:i, key:'page', start:{length:size,index:i,local:0,type:'navigate',activation:'push'}
    })),at:size-1};
    let level = [{tab:initial, path:''}];
    for (let depth=0; depth<=4; depth++) {
      const next: typeof level = [];
      for (const {tab,path} of level) {
        const {entries,at} = tab;
        const {site,start,key,index} = entries[at]!;
        if (site === 'app') {
          // No storage input: empty and inaccessible storage give the same answer.
          for (const api of [true,false]) {
            const yes = canPushEarly(api ? start : {...start,local:undefined,activation:undefined}, {
              length:entries.length, index, key, shownKey:'page', sameAddress:true,
              local:api ? local(entries,at) : undefined, canGoForward:api && entries[at+1]?.site === site,
            });
            checked++;
            if (yes && at < entries.length-1) throw Error(`size=${size}, api=${api}: ${path}`);
            if (!yes && at === entries.length-1) conservative++;
          }
        }
        if (depth < 4) for (const step of steps) {
          const result = move(tab,step);
          if (result) next.push({tab:result,path:path+' / '+step});
        }
      }
      level = next;
    }
  }
  expect(checked).toBe(146634);
  // A change in the number of deferred visits deserves a look, even if none lost Forward.
  expect(conservative).toBe(95590);
});

it.each([1, 2, 8])('pushes immediately on an ordinary arrival at position %i', length => {
  expect(canPushEarly({length,type:'navigate',activation:'push',local:0},
    {length,local:0,shownKey:'page',key:'page',sameAddress:true})).toBe(true);
});
