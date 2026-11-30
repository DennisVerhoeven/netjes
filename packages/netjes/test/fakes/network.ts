/**
 * The network a service worker's `fetch` reaches, for tests. It is up or down, can hold each answer for a number of
 * milliseconds (under Vitest's fake timers, so no test waits for real), and can hold the answers to chosen URLs until
 * the test releases them, so a response can arrive after others that were asked for later.
 */
type Handler = (request: Request) => Response | Promise<Response>;

type Held = { request: Request; release: () => void };

export class FakeNetwork {
  /** `down` fails every request as a lost connection does. */
  state: 'up' | 'down' = 'up';
  /** Milliseconds each answer takes; `Infinity` never answers. */
  delay = 0;
  /** Every request, in the order the worker made them. */
  readonly requests: Request[] = [];
  private readonly routes = new Map<string, Handler>();
  private readonly holding = new Set<string>();
  private readonly held: Held[] = [];
  private readonly waiting: { path: string; resolve: (request: Request) => void }[] = [];
  private readonly origin: string;

  constructor(origin: string) {
    this.origin = origin;
  }

  /** Answers requests for `path` (path and query, no origin) with `handler`. */
  route(path: string, handler: Handler): this {
    this.routes.set(new URL(path, this.origin).href, handler);
    return this;
  }

  /** Holds every answer to `path` until `release(path)`. */
  hold(path: string): void {
    this.holding.add(new URL(path, this.origin).href);
  }

  /** Releases the oldest held answer to `path`. */
  release(path: string): void {
    const href = new URL(path, this.origin).href;
    const index = this.held.findIndex((held) => held.request.url === href);
    if (index < 0) throw new Error(`FakeNetwork: no held request for ${path}`);
    const [held] = this.held.splice(index, 1);
    held?.release();
  }

  /** Resolves with the next request for `path` (or the one already made, if one is held). */
  arrival(path: string): Promise<Request> {
    const href = new URL(path, this.origin).href;
    const held = this.held.find((h) => h.request.url === href);
    if (held) return Promise.resolve(held.request);
    return new Promise((resolve) => this.waiting.push({ path: href, resolve }));
  }

  /** The requests made for `path`. */
  requestsFor(path: string): Request[] {
    const href = new URL(path, this.origin).href;
    return this.requests.filter((request) => request.url === href);
  }

  readonly fetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
    const request = new Request(input, init);
    this.requests.push(request);
    if (this.state === 'down') {
      this.notify(request);
      throw new TypeError('Failed to fetch');
    }
    // The server answers when the request reaches it, as the visitor it is then; holding and delay only slow the way back.
    const handler = this.routes.get(request.url);
    const response = handler ? await handler(request.clone()) : new Response('Not found', { status: 404, headers: { 'Content-Type': 'text/plain' } });
    if (this.holding.has(request.url)) {
      await new Promise<void>((release) => {
        this.held.push({ request, release });
        this.notify(request);
      });
    } else {
      this.notify(request);
    }
    if (this.delay > 0) await new Promise((resolve) => (Number.isFinite(this.delay) ? setTimeout(resolve, this.delay) : undefined));
    return response;
  };

  private notify(request: Request) {
    for (let i = this.waiting.length - 1; i >= 0; i--) {
      const waiter = this.waiting[i];
      if (waiter?.path === request.url) {
        this.waiting.splice(i, 1);
        waiter.resolve(request);
      }
    }
  }
}
