import { expect, it } from 'vitest';
import { canPushEarly } from '../src/router.tsx';

type Start = Parameters<typeof canPushEarly>[0];
type Entry = { frame?: boolean; address?: string; shown?: string; site: string; start: Start; key: string | undefined; index: number };
type Tab = { entries: Entry[]; at: number };
const steps = ['append', 'away', 'replace', 'replace away', 'reload', 'back', 'forward', 'back two', 'forward two',
  'fragment', 'frame', 'edit address', 'push address', 'pushState', 'replaceState', 'router push', 'duplicate', 'restore', 'cached Back'];

function local(entries: Entry[], at: number) {
  let first = at;
  while (first && entries[first-1]!.site === entries[at]!.site) first--;
  // Frame navigations add joint history steps without advancing the top-level Navigation API.
  return entries.slice(first+1,at+1).filter(entry => !entry.frame).length;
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
  const push = ['frame','push address','append','away','fragment','pushState','router push'].includes(step);
  if (push) {
    entries.splice(++at);
    if (at === 50) { entries.shift(); at--; }
  }
  const site = step.includes('away') ? 'other' : ['append','replace'].includes(step) ? 'app' : entries[at]?.site ?? old.site;
  const same = ['frame','edit address','push address','fragment','pushState','replaceState','router push'].includes(step);
  if (step === 'frame') {
    entries[at] = {...old,frame:true};
    return {entries,at};
  }
  if (step === 'edit address' || step === 'push address') {
    entries[at] = {...old, frame:false, address:'/alias'};
    return {entries,at};
  }
  const index = same ? old.index + Number(push) : at;
  const saved = delta || ['reload','duplicate','restore'].includes(step) ? entries[at]?.key : undefined;
  const key = ['pushState','replaceState'].includes(step) ? undefined : 'page';
  const start: Start = same && step !== 'router push' ? old.start : {length:0};
  // All entries in this document share the router's last observation of an append.
  if (step === 'router push') {
    entries.forEach((entry,i) => { if (entry.start === old.start) entries[i] = {...entry,start}; });
  }
  const address = step === 'fragment' ? '/page#part' : '/page';
  entries[at] = { site, key, start, index, address, shown:address };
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
        const {site,start,key,index,address,shown} = entries[at]!;
        if (site === 'app') {
          // No storage input: empty and inaccessible storage give the same answer.
          for (const api of [true,false]) {
            const yes = canPushEarly(api ? start : {...start,local:undefined,activation:undefined}, {
              length:entries.length, index, key, shownKey:'page', sameAddress:address === shown,
              local:api ? local(entries,at) : undefined, canGoForward:api && entries.slice(at+1).find(entry => !entry.frame)?.site === site,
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
  // A change in the number of deferred visits deserves a look, even if none lost Forward.
  expect([checked,conservative]).toEqual([352558,250296]);
});

it.each([1, 2, 8])('pushes immediately on an ordinary arrival at position %i', length => {
  expect(canPushEarly({length,type:'navigate',activation:'push',local:0},
    {length,local:0,shownKey:'page',key:'page',sameAddress:true})).toBe(true);
});

it('accepts a single fresh entry without performance timing', () => {
  expect(canPushEarly({length:1},{length:1,key:'page',shownKey:'page',sameAddress:true})).toBe(true);
});

const start = {length:4, type:'navigate', activation:'push', local:2, index:3};
const now = {length:4, local:2, index:3, key:'page', shownKey:'page', sameAddress:true};
it.each([
  // A positive browser signal takes precedence even if our snapshot appears to say otherwise.
  ['Forward is available', start, {...now,canGoForward:true}],
  ['replaceState kept the key but changed the URL', start, {...now,sameAddress:false}],
  ['Back without the Navigation API', {...start,local:undefined,type:'own'}, {...now,local:undefined,index:2}],
  // A retained key can identify a restored entry even if timing suggests a fresh load.
  ['saved entry', {...start,key:'saved'}, now],
  // Fail closed on conflicting signals. The model only emits consistent activation and timing pairs.
  ['reload timing with push activation', {...start,type:'reload'}, now],
  ['a script truncated history after Back', start, {...now,length:3,local:1}],
  // Detached entries report -1. They are never a trustworthy starting position.
  ['detached entry', {...start,local:-1}, {...now,local:0,length:5}],
  ['a frame added a joint history entry', start, {...now,length:5}],
] as const)('waits for the page after %s', (_, from, current) => {
  expect(canPushEarly(from,current)).toBe(false);
});
