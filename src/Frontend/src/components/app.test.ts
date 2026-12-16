import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import shell from '../../index.html?raw';
import { makeBoard, makeItem } from '../test/fixtures';
import { App, BOARD_TIMEOUT_MS, itemIdFromUrl, urlWithItem } from './app';

describe('card links (1.13.0)', () => {
  it('reads the card id from ?item=', () => {
    expect(itemIdFromUrl('http://host:16802/?item=31')).toBe(31);
    expect(itemIdFromUrl('http://host/?type=Bug&item=7')).toBe(7);
  });

  it('ignores missing or malformed ids', () => {
    expect(itemIdFromUrl('http://host/')).toBeNull();
    expect(itemIdFromUrl('http://host/?item=abc')).toBeNull();
    expect(itemIdFromUrl('http://host/?item=0')).toBeNull();
    expect(itemIdFromUrl('http://host/?item=-3')).toBeNull();
    expect(itemIdFromUrl('http://host/?item=12345678901')).toBeNull();
  });

  it('adds and removes the card, keeping everything else', () => {
    expect(urlWithItem('http://host/?x=1', 31)).toBe('http://host/?x=1&item=31');
    expect(urlWithItem('http://host/?x=1&item=31', null)).toBe('http://host/?x=1');
    expect(urlWithItem('http://host/?item=31#top', 32)).toBe('http://host/?item=32#top');
  });
});

describe('loading the board (1.25.2)', () => {
  const board = makeBoard({ New: [makeItem({ id: 1, title: 'First card' })] });
  const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
  let fetchMock: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    // The real page markup, so the App finds every element it needs.
    document.body.innerHTML = new DOMParser().parseFromString(shell, 'text/html').body.innerHTML;
    fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  const boardRequests = () => fetchMock.mock.calls.filter(([url]) => String(url).includes('board'));
  const notice = () => document.getElementById('notice')!;
  const cardOnBoard = () => document.querySelector('article[data-card-id="1"]');

  it('a background refresh waits for a slow board request instead of throwing its answer away', async () => {
    let answer!: (r: Response) => void;
    fetchMock.mockImplementationOnce(() => new Promise<Response>((resolve) => { answer = resolve; }));
    const app = new App(document);

    const first = app.refresh();
    // Ten seconds later the slow request is still on its way: no second request replaces it.
    await app.refreshInBackground();
    await app.refreshInBackground();
    expect(boardRequests()).toHaveLength(1);

    answer(json(board));
    await first;
    expect(cardOnBoard()).not.toBeNull();
  });

  it('a board request that hangs is given up with a message, and the next tick loads it', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    fetchMock.mockImplementationOnce((_url: string, init: RequestInit) => new Promise<Response>((_resolve, reject) => {
      init.signal!.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')));
    }));
    const app = new App(document);

    const first = app.refresh();
    await vi.advanceTimersByTimeAsync(BOARD_TIMEOUT_MS);
    await first;
    expect(notice().hidden).toBe(false);
    expect(notice().textContent).toContain('taking too long');

    fetchMock.mockResolvedValueOnce(json(board));
    await app.refreshInBackground();
    expect(cardOnBoard()).not.toBeNull();
    expect(notice().hidden).toBe(true);
  });

  it('a board that fails to draw shows why and is drawn again on the next tick, not hidden', async () => {
    fetchMock.mockImplementation(async () => json(board));
    const app = new App(document);
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    vi.spyOn(app.boardView, 'render').mockImplementationOnce(() => { throw new Error('boom'); });

    await app.refresh();
    expect(notice().hidden).toBe(false);
    expect(notice().textContent).toContain('The board could not be drawn (boom)');
    expect(cardOnBoard()).toBeNull();

    // Same data next time: before 1.25.2 this counted as "nothing changed" and the error was cleared.
    await app.refreshInBackground();
    expect(cardOnBoard()).not.toBeNull();
    expect(notice().hidden).toBe(true);
  });
});

describe('product boards (1.30.0)', () => {
  const products = [
    { id: 1, name: 'ProveOut/CallOut', sortOrder: 0, programs: ['ProveOut', 'CallOut'] },
    { id: 2, name: 'ReadOut', sortOrder: 1, programs: ['ReadOut'] },
  ];
  const summaries = [
    { id: 1, name: 'ProveOut/CallOut', itemCount: 1, awaitingAgentCount: 0, unreadReplyCount: 0 },
    { id: 2, name: 'ReadOut', itemCount: 1, awaitingAgentCount: 0, unreadReplyCount: 2 },
  ];
  const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
  const boardFor = () => {
    const board = makeBoard({ New: [makeItem({ id: 1, title: 'A card', product: 'ProveOut/CallOut' })] });
    return { ...board, metadata: { ...board.metadata, products: summaries } };
  };
  let fetchMock: ReturnType<typeof vi.fn>;
  let productsResponse: () => Response;

  beforeAll(() => {
    // jsdom's <dialog> support is incomplete; a minimal stand-in is enough here.
    const proto = HTMLDialogElement.prototype as HTMLDialogElement & { showModal: () => void; close: () => void };
    if (!('open' in proto)) {
      Object.defineProperty(proto, 'open', { get(this: HTMLDialogElement) { return this.hasAttribute('open'); }, configurable: true });
    }
    proto.showModal = function (this: HTMLDialogElement) { this.setAttribute('open', ''); };
    proto.close = function (this: HTMLDialogElement) { this.removeAttribute('open'); this.dispatchEvent(new Event('close')); };
  });

  beforeEach(() => {
    document.body.innerHTML = new DOMParser().parseFromString(shell, 'text/html').body.innerHTML;
    localStorage.clear();
    window.history.replaceState(null, '', '/');
    productsResponse = () => json(products);
    fetchMock = vi.fn(async (url: string) => {
      const u = String(url);
      if (u.includes('api/ui/products')) return productsResponse();
      if (u.includes('api/ui/board')) return json(boardFor());
      if (u.includes('api/ui/workitems/5')) return json(makeItem({ id: 5, title: 'Over there', product: 'ReadOut' }));
      return json({});
    });
    vi.stubGlobal('fetch', fetchMock);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  const boardUrls = () => fetchMock.mock.calls.map(([url]) => String(url)).filter((u) => u.includes('api/ui/board'));
  const tab = (slug: string) => document.querySelector<HTMLButtonElement>(`[data-testid="product-tab-${slug}"]`)!;

  it('opens on the product in the link, else the one shown last, else the first', async () => {
    window.history.replaceState(null, '', '/?product=readout');
    let app = new App(document);
    await app.loadProducts();
    expect(app.currentProduct).toBe('ReadOut');

    window.history.replaceState(null, '', '/');
    localStorage.setItem('qatrack_product', 'ReadOut');
    app = new App(document);
    await app.loadProducts();
    expect(app.currentProduct).toBe('ReadOut');

    localStorage.clear();
    window.history.replaceState(null, '', '/');
    app = new App(document);
    await app.loadProducts();
    expect(app.currentProduct).toBe('ProveOut/CallOut');
    expect(window.location.search).toBe('?product=proveout-callout');
    expect(document.title).toBe('QATrack · ProveOut/CallOut');
    expect(document.getElementById('board-heading')!.textContent).toBe('ProveOut/CallOut board');
  });

  it('loads only the shown product’s board, also when the toolbar filters change', async () => {
    const app = new App(document);
    await app.loadProducts();
    await app.refresh();
    expect(boardUrls().at(-1)).toContain('product=ProveOut%2FCallOut');

    const type = document.querySelector<HTMLSelectElement>('[data-testid="filter-type"]')!;
    type.value = 'Bug';
    type.dispatchEvent(new Event('change'));
    await vi.waitFor(() => expect(boardUrls().at(-1)).toContain('type=Bug'));
    expect(boardUrls().at(-1)).toContain('product=ProveOut%2FCallOut');
  });

  it('switches to the other product’s board from its tab, which shows its unread AI replies', async () => {
    const app = new App(document);
    await app.loadProducts();
    await app.refresh();
    expect(tab('readout').textContent).toContain('2');

    tab('readout').click();

    await vi.waitFor(() => expect(boardUrls().at(-1)).toContain('product=ReadOut'));
    expect(app.currentProduct).toBe('ReadOut');
    expect(tab('readout').getAttribute('aria-pressed')).toBe('true');
    expect(window.location.search).toBe('?product=readout');
    expect(localStorage.getItem('qatrack_product')).toBe('ReadOut');
    expect(document.querySelector('[data-testid="product-switcher"]')!.getAttribute('data-accent')).toBe('1');
  });

  it('a card opened from another product brings its board along, and says so', async () => {
    const app = new App(document);
    await app.loadProducts();
    await app.refresh();

    await app.dialog.openExisting(5);

    await vi.waitFor(() =>
      expect(document.querySelector('[data-testid="product-status"]')!.textContent).toContain('Case 5 is in ReadOut'));
    expect(app.currentProduct).toBe('ReadOut');
    expect(boardUrls().at(-1)).toContain('product=ReadOut');
    expect(app.dialog.isOpen).toBe(true);
    expect(document.querySelector('[data-testid="dialog-product-chip"]')!.textContent).toBe('ReadOut');
  });

  it('without the product list, takes it from the board and then shows the first product', async () => {
    productsResponse = () => json({ title: 'Oops' }, 500);
    const app = new App(document);
    await app.loadProducts();
    expect(app.currentProduct).toBeNull();

    await app.refresh();

    await vi.waitFor(() => expect(boardUrls().at(-1)).toContain('product=ProveOut%2FCallOut'));
    expect(app.currentProduct).toBe('ProveOut/CallOut');
  });
});
