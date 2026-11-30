/**
 * The events a service worker gets, for tests: fetch, install and activate, and a message with a port. Each collects
 * what the worker passes to `respondWith` and `waitUntil`, and `done()` waits for all of it.
 */
export class FakeExtendableEvent {
  protected readonly pending: Promise<unknown>[] = [];

  waitUntil(promise: Promise<unknown>): void {
    this.pending.push(promise);
  }

  /** Waits for everything the worker asked the browser to wait for, also what it added meanwhile. */
  async done(): Promise<void> {
    let seen = 0;
    while (seen < this.pending.length) {
      const batch = this.pending.slice(seen);
      seen = this.pending.length;
      await Promise.all(batch);
    }
  }
}

export class FakeFetchEvent extends FakeExtendableEvent {
  readonly request: Request;
  /** What the worker answered with, if it answered. */
  response: Promise<Response> | undefined;

  constructor(request: Request, mode?: RequestMode) {
    super();
    // A Request cannot be made with mode `navigate` by script; the browser makes those for page loads.
    if (mode) Object.defineProperty(request, 'mode', { value: mode });
    this.request = request;
  }

  respondWith(response: Response | Promise<Response>): void {
    if (this.response) throw new Error('FakeFetchEvent: respondWith called twice');
    this.response = Promise.resolve(response);
    this.pending.push(this.response.catch(() => {}));
  }

  /** The answer the page gets, failing the test when the worker left the request to the browser. */
  async answer(): Promise<Response> {
    if (!this.response) throw new Error('FakeFetchEvent: the worker did not answer');
    return this.response;
  }
}

/** A navigation: the browser loading a document. */
export const navigation = (url: string) => new FakeFetchEvent(new Request(url, { headers: { Accept: 'text/html' } }), 'navigate');

/** The client router asking for a page's payload. */
export const payloadRequest = (url: string, headers: Record<string, string> = {}) =>
  new FakeFetchEvent(new Request(url, { headers: { 'X-Netjes-Data': '1', Accept: 'application/json', ...headers } }), 'cors');

export class FakePort {
  readonly messages: unknown[] = [];
  onMessage: ((message: unknown) => void) | undefined;

  postMessage(message: unknown): void {
    this.messages.push(message);
    this.onMessage?.(message);
  }
}

export class FakeMessageEvent extends FakeExtendableEvent {
  readonly data: unknown;
  readonly ports: readonly FakePort[];

  constructor(data: unknown, port = new FakePort()) {
    super();
    this.data = data;
    this.ports = [port];
  }

  get port(): FakePort {
    return this.ports[0] as FakePort;
  }
}
