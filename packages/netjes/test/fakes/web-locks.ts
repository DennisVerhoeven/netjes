/**
 * The Web Locks API (`navigator.locks`) as a worker and its pages share it: one holder of a name at a time, in the order
 * they asked. `held` names the locks held right now, so a test can check that a write happened under one, and `holders`
 * numbers each grant, so a test can tell which piece of work a call belongs to.
 */
export class FakeLocks {
  readonly held = new Set<string>();
  readonly requested: string[] = [];
  /** The grant that holds each name now, numbered from 1 in the order they were given. */
  readonly holders = new Map<string, number>();
  private grants = 0;
  private readonly tails = new Map<string, Promise<unknown>>();
  private readonly contention: { name: string; resolve: () => void }[] = [];

  /** Resolves once someone asks for `name` while it is held, and so has to wait. */
  contended(name: string): Promise<void> {
    return new Promise((resolve) => this.contention.push({ name, resolve }));
  }

  request<T>(name: string, callback: () => Promise<T>): Promise<T> {
    this.requested.push(name);
    if (this.held.has(name)) {
      for (const waiter of this.contention.filter((w) => w.name === name)) {
        this.contention.splice(this.contention.indexOf(waiter), 1);
        waiter.resolve();
      }
    }
    const run = (this.tails.get(name) ?? Promise.resolve()).then(async () => {
      this.held.add(name);
      this.holders.set(name, ++this.grants);
      try {
        return await callback();
      } finally {
        this.held.delete(name);
        this.holders.delete(name);
      }
    });
    this.tails.set(
      name,
      run.catch(() => {}),
    );
    return run;
  }
}
