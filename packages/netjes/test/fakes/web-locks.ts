/**
 * The Web Locks API (`navigator.locks`) as a worker and its pages share it: one holder of a name at a time, in the order
 * they asked. `held` names the locks held right now, so a test can check that a write happened under one.
 */
export class FakeLocks {
  readonly held = new Set<string>();
  readonly requested: string[] = [];
  private readonly tails = new Map<string, Promise<unknown>>();

  request<T>(name: string, callback: () => Promise<T>): Promise<T> {
    this.requested.push(name);
    const run = (this.tails.get(name) ?? Promise.resolve()).then(async () => {
      this.held.add(name);
      try {
        return await callback();
      } finally {
        this.held.delete(name);
      }
    });
    this.tails.set(
      name,
      run.catch(() => {}),
    );
    return run;
  }
}
