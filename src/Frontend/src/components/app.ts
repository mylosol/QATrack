/**
 * Application controller: owns the board state and wires the toolbar, board
 * view, dialog and announcer together. All server calls go through ApiClient.
 */
import { ApiClient, ApiError } from '../services/apiClient';
import { ReadState } from '../services/readState';
import { type Board, type BoardFilter, PRIORITY_LABELS, type Product, type WorkItem, type WorkItemState } from '../services/types';
import { Announcer } from './announcer';
import { BackToTop } from './backToTop';
import { BoardView, type Placement } from './board';
import { CaseLookup } from './caseLookup';
import { SearchBox } from './searchBox';
import { setHighlights } from './searchHighlight';
import { byId, h } from './dom';
import { FilterToolbar } from './filterToolbar';
import { findProduct, loadProduct, productFromUrl, ProductSwitcher, saveProduct, urlWithProduct } from './productSwitcher';
import { ThemeSwitcher } from './themeSwitcher';
import { WorkItemDialog } from './workItemDialog';

/**
 * How often the board checks for changes made by other people and agents, so
 * they appear without a reload (10 s since 1.23.0, was 30 s).
 */
export const AUTO_REFRESH_MS = 10_000;

/**
 * A board request still unanswered after this long is abandoned with a message
 * and tried again on the next tick (1.25.2), so a stalled connection can't leave
 * the board on "Loading board…".
 */
export const BOARD_TIMEOUT_MS = 20_000;

/** Query parameter that opens a card: /?item=31 (the in-app report receipt links here, 1.13.0). */
export const ITEM_PARAM = 'item';

/** The card id in a board link, or null. */
export function itemIdFromUrl(href: string): number | null {
  const raw = new URL(href).searchParams.get(ITEM_PARAM);
  if (!raw || !/^\d{1,9}$/.test(raw)) return null;
  const id = Number(raw);
  return id > 0 ? id : null;
}

/** The same link with the open card (or none) in it. */
export function urlWithItem(href: string, id: number | null): string {
  const url = new URL(href);
  if (id === null) url.searchParams.delete(ITEM_PARAM);
  else url.searchParams.set(ITEM_PARAM, String(id));
  return url.toString();
}

export class App {
  readonly api: ApiClient;
  readonly announcer: Announcer;
  readonly boardView: BoardView;
  readonly toolbar: FilterToolbar;
  readonly dialog: WorkItemDialog;
  readonly themeSwitcher: ThemeSwitcher;
  /** Floating "Top" button (1.21.0). */
  readonly backToTop: BackToTop;
  /** Search box in the header (1.26.0). */
  readonly searchBox: SearchBox;
  /** "Go to case" box in the header (1.20.0). */
  readonly caseLookup: CaseLookup;
  /** Per-browser read tracking for comments (1.10.0). */
  readonly readState = new ReadState();
  /** Which product's board is shown (1.30.0). */
  readonly productSwitcher: ProductSwitcher;

  private board: Board | null = null;
  /** The last loaded board as received, to skip re-rendering when nothing changed. */
  private boardJson = '';
  /** Moves being saved: a background refresh then could briefly show the card back where it was. */
  private savingMoves = 0;
  /** Board requests on their way (1.25.2): a background refresh waits for them instead of replacing them. */
  private loading = 0;
  /** The board search (1.26.0): its words, and the cases that matched. */
  private searchTerms: string[] = [];
  private searchHits: ReadonlySet<number> = new Set();
  private filter: BoardFilter = {};
  /** The products (1.30.0), and the one whose board is shown (null until they are known). */
  private products: Product[] = [];
  private product: string | null = null;
  private requestSeq = 0;
  private readonly notice: HTMLElement;
  private readonly boardRoot: HTMLElement;

  /**
   * @param doc      Document hosting the shell (index.html).
   * @param options  onUnauthorized: called when board data is refused with 401
   *                 (sign-in required, expired, or the password was changed).
   */
  constructor(doc: Document = document, options: { onUnauthorized?: () => void } = {}) {
    this.boardRoot = byId('board-root', doc);
    this.notice = byId('notice', doc);
    this.announcer = new Announcer(byId('live-polite', doc), byId('live-assertive', doc));

    this.productSwitcher = new ProductSwitcher(byId('product-switcher', doc), {
      onSelect: (name) => void this.switchProduct(name),
    });

    this.toolbar = new FilterToolbar(byId('toolbar', doc), {
      onFilterChange: (filter) => {
        // The toolbar's filters apply within the product shown.
        this.filter = { ...filter, product: this.product ?? undefined };
        void this.refresh({ announceSummary: true });
      },
      onNewItem: () => this.dialog.openNew(),
      onMarkAllRead: () => {
        const items = this.board?.columns.flatMap((c) => c.items) ?? [];
        const count = this.readState.markAllRead(items);
        this.announcer.announce(`Marked ${count} card${count === 1 ? '' : 's'} as read.`);
      },
    });

    this.api = new ApiClient({
      getDisplayName: () => this.toolbar.displayName,
      onUnauthorized: options.onUnauthorized,
    });

    this.boardView = new BoardView(this.boardRoot, {
      onMove: (id, from, to, place) => void this.moveCard(id, from, to, place),
      onOpen: (id) => void this.dialog.openExisting(id).catch((err) => this.showError(err)),
      announce: (message, politeness) => this.announcer.announce(message, politeness),
    });

    this.caseLookup = new CaseLookup(byId('case-lookup', doc), {
      open: (id) => this.dialog.openExisting(id),
    });

    this.searchBox = new SearchBox(byId('search', doc), {
      // Within the product shown (1.30.0).
      search: (query) => this.api.search(query, this.product),
      open: (id, historyId) => this.dialog.openExisting(id, { historyId }),
      onChange: (terms, hits) => {
        this.searchTerms = terms;
        this.searchHits = hits;
        this.markSearchOnBoard();
        this.dialog.highlightSearch();
      },
      displayName: () => this.toolbar.displayName,
    });

    this.backToTop = new BackToTop(byId('back-to-top-root', doc), byId('board', doc));

    this.themeSwitcher = new ThemeSwitcher(byId('theme-switcher-root', doc), doc.documentElement, this.announcer);

    this.dialog = new WorkItemDialog(byId<HTMLDialogElement>('work-item-dialog', doc), this.api, this.announcer, {
      onChanged: (item, action) => void this.onItemChanged(item, action),
      tags: () => this.board?.metadata.tags ?? [],
      onRead: () => void this.refresh({ quiet: true }),
      readState: this.readState,
      displayName: () => this.toolbar.displayName,
      searchTerms: () => this.searchTerms,
      // New cards go to the product shown; the dialog can move a card to another (1.30.0).
      product: () => this.product,
      products: () => this.products.map((p) => p.name),
      onOpened: (item) => this.followCard(item),
      // Keep the open card in the address bar, so the link can be copied and shared.
      onOpenChange: (id) => {
        const next = urlWithItem(window.location.href, id);
        if (next !== window.location.href) window.history.replaceState(window.history.state, '', next);
      },
    });
  }

  /** Initial load + background refresh. */
  start(): void {
    // Read/unread changes (here or in another tab) only need a re-render.
    this.readState.onChange(() => this.renderBoard());
    void this.loadProducts().then(() => this.refresh()).then(() => this.openLinkedItem());
    // Keep the board current (1.23.0). This also runs while a card is open: only
    // the board behind it is updated, never the open card or what is typed in it.
    window.setInterval(() => void this.refreshInBackground(), AUTO_REFRESH_MS);
    // Coming back to the tab catches up at once instead of waiting for the next tick.
    document.addEventListener('visibilitychange', () => void this.refreshInBackground());
  }

  /**
   * Picks up changes made elsewhere. Skipped while the tab is hidden, while a
   * card is being dragged or moved with the keyboard, while a move is saving,
   * and while a board request is still on its way: replacing it would throw its
   * answer away, and on a slow connection no answer would ever be shown (1.25.2).
   */
  refreshInBackground(): Promise<Board | null> {
    if (document.hidden || this.isInteracting() || this.savingMoves > 0 || this.loading > 0) return Promise.resolve(null);
    return this.refresh({ quiet: true, background: true });
  }

  /**
   * Picks the board to show first (1.30.0): the product in the link (/?product=readout),
   * else the one this browser showed last, else the first. Without the list (an
   * older server, or a failed request) the board shows every card until a board
   * answer names the products.
   */
  async loadProducts(): Promise<void> {
    try {
      this.products = await this.api.getProducts();
    } catch {
      this.products = [];
    }
    const chosen = findProduct(this.products, productFromUrl(window.location.href))
      ?? findProduct(this.products, loadProduct())
      ?? this.products[0];
    this.setProduct(chosen?.name ?? null);
  }

  /** The product whose board is shown (1.30.0). */
  get currentProduct(): string | null {
    return this.product;
  }

  /** Makes `name` the product shown: filter, switcher, address bar, page title. Does not load the board. */
  private setProduct(name: string | null): void {
    this.product = name;
    this.filter = { ...this.filter, product: name ?? undefined };
    if (name) saveProduct(name);
    const next = urlWithProduct(window.location.href, name);
    if (next !== window.location.href) window.history.replaceState(window.history.state, '', next);
    document.title = name ? `QATrack · ${name}` : 'QATrack Board';
    const heading = document.getElementById('board-heading');
    if (heading) heading.textContent = name ? `${name} board` : 'Kanban board';
    this.productSwitcher.setProducts(this.products, name);
  }

  /** Shows another product's board (1.30.0). The open card, if any, stays open. */
  async switchProduct(name: string, options: { message?: string } = {}): Promise<void> {
    if (name === this.product || !findProduct(this.products, name)) return;
    this.setProduct(name);
    this.productSwitcher.clearMessage();
    // Search words stay; the results are now this product's.
    if (this.searchBox.terms.length > 0) void this.searchBox.searchNow();
    await this.refresh();
    const message = options.message ?? `Showing the ${name} board.`;
    if (options.message) this.productSwitcher.say(message);
    this.announcer.announce(message);
  }

  /** A card opened from another product (a link, or Go to case) brings its board along (1.30.0). */
  private followCard(item: WorkItem): void {
    if (!item.product || !this.product || item.product === this.product) return;
    void this.switchProduct(item.product, {
      message: `Case ${item.id} is in ${item.product}: showing the ${item.product} board.`,
    });
  }

  /** Opens the card named in the address bar (/?item=31), e.g. from a report receipt link. */
  private openLinkedItem(): void {
    const id = itemIdFromUrl(window.location.href);
    if (id === null || this.dialog.isOpen) return;
    void this.dialog.openExisting(id).catch(() => {
      // Already announced by the dialog; drop the dead link from the address bar.
      window.history.replaceState(window.history.state, '', urlWithItem(window.location.href, null));
    });
  }

  /** Drag or keyboard grab in progress - a refresh would yank the card away. */
  protected isInteracting(): boolean {
    return this.boardView.isInteracting;
  }

  /** The last loaded board. */
  get currentBoard(): Board | null {
    return this.board;
  }

  /**
   * Reloads the board. Out-of-order responses are discarded so a slow
   * request can never overwrite a newer one. A background refresh leaves the
   * board untouched when nothing changed.
   */
  async refresh(options: { quiet?: boolean; announceSummary?: boolean; focusId?: number; background?: boolean } = {}): Promise<Board | null> {
    const seq = ++this.requestSeq;
    if (!options.quiet) this.boardRoot.setAttribute('aria-busy', 'true');
    this.loading++;
    try {
      const board = await this.api.getBoard(this.filter, { timeoutMs: BOARD_TIMEOUT_MS });
      if (seq !== this.requestSeq) return null;
      // A move started while this was loading: its own refresh will show the result.
      if (options.background && (this.savingMoves > 0 || this.isInteracting())) return null;
      const json = JSON.stringify(board);
      if (options.background && json === this.boardJson) {
        this.clearError();
        return board;
      }
      this.board = board;
      this.syncProducts(board);
      const summary = this.renderBoard();
      // Only once it is on screen: a board that failed to draw is drawn again next time (1.25.2).
      this.boardJson = json;
      if (options.announceSummary) this.announcer.announce(summary);
      if (options.focusId !== undefined) this.boardView.focusCard(options.focusId);
      this.clearError();
      return board;
    } catch (err) {
      if (seq === this.requestSeq) {
        this.boardRoot.removeAttribute('aria-busy');
        if (!(err instanceof ApiError)) console.error('QATrack: the board could not be drawn.', err);
        this.showError(
          err instanceof ApiError ? err : new Error(`The board could not be drawn (${err instanceof Error ? err.message : String(err)}). It will try again by itself.`),
          () => void this.refresh(),
        );
      }
      return null;
    } finally {
      this.loading--;
    }
  }

  /**
   * Renders the last loaded board: marks cards unread for this browser,
   * applies the client-side "Unread by me" filter, and updates the toolbar.
   * Returns the summary text.
   */
  renderBoard(): string {
    const board = this.board;
    if (!board) return '';
    const unreadOnly = Boolean(this.filter.unreadOnly);
    let unreadCount = 0;
    const columns = board.columns.map((column) => {
      const items = column.items.map((item) => {
        const unread = this.readState.isUnread(item);
        if (unread) unreadCount++;
        return { ...item, unread };
      });
      return { ...column, items: unreadOnly ? items.filter((i) => i.unread) : items };
    });
    this.boardView.render({ ...board, columns });
    this.markSearchOnBoard();
    this.toolbar.setTags(board.metadata.tags ?? []);
    this.toolbar.setDiscussionCounts(unreadCount, board.metadata.awaitingAgentCount ?? 0);
    const visible = columns.reduce((n, c) => n + c.items.length, 0);
    const total = board.columns.reduce((n, c) => n + c.itemCount, 0);
    return this.toolbar.setSummary(visible, total);
  }

  /**
   * Each board answer carries every product's counts (1.30.0): the other tabs show their
   * unread AI replies. When the product list could not be loaded at the start, it comes from here.
   */
  private syncProducts(board: Board): void {
    const summaries = board.metadata.products;
    if (!summaries || summaries.length === 0) return;
    if (this.products.length === 0) {
      this.products = summaries.map((p, i) => ({ id: p.id, name: p.name, sortOrder: i, programs: [] }));
      if (!this.product) {
        const chosen = findProduct(this.products, productFromUrl(window.location.href))
          ?? findProduct(this.products, loadProduct())
          ?? this.products[0];
        if (chosen) {
          this.setProduct(chosen.name);
          void this.refresh();
        }
      }
    }
    this.productSwitcher.setProducts(summaries, this.product);
  }

  /** Outlines the cases the search found and highlights its words in card titles (1.26.0). */
  private markSearchOnBoard(): void {
    const searching = this.searchTerms.length > 0;
    for (const card of this.boardRoot.querySelectorAll<HTMLElement>('article[data-card-id]')) {
      card.classList.toggle('search-hit', searching && this.searchHits.has(Number(card.dataset.cardId)));
    }
    setHighlights('board', this.searchTerms, { title: [...this.boardRoot.querySelectorAll('.card-title')] });
  }

  /**
   * Persists a column move or a new spot in the work order (1.22.0), then
   * announces it, a priority that changed to match, and any WIP overage (spec 5.2).
   * Moves that exceed a WIP limit are allowed but flagged, like Azure DevOps.
   */
  async moveCard(id: number, from: WorkItemState, to: WorkItemState, place?: Placement): Promise<boolean> {
    const before = this.findItem(id);
    const title = before?.title ?? `Work item ${id}`;
    this.savingMoves++;
    try {
      if (place) await this.api.positionWorkItem(id, { state: to, afterId: place.afterId, beforeId: place.beforeId });
      else await this.api.updateWorkItem(id, { state: to });
    } catch (err) {
      this.showError(err);
      this.announcer.announce(`Could not move "${title}". ${err instanceof Error ? err.message : ''}`, 'assertive');
      await this.refresh({ quiet: true, focusId: id });
      return false;
    } finally {
      this.savingMoves--;
    }

    const board = await this.refresh({ quiet: true, focusId: id });
    const column = board?.columns.find((c) => c.state === to);
    const toName = column?.name ?? to;
    const fromName = board?.columns.find((c) => c.state === from)?.name ?? from;
    const after = this.findItem(id);
    const where = place && after?.rank ? `, place ${after.rank} of ${column?.itemCount ?? after.rank}` : '';
    this.announcer.announce(
      (from === to ? `Moved "${title}" in ${toName}${where}.` : `Moved "${title}" from ${fromName} to ${toName}${where}.`) +
        (before && after && after.priority !== before.priority
          ? ` Priority is now ${after.priority} - ${PRIORITY_LABELS[after.priority] ?? after.priority}, to match the cards around it.`
          : ''),
    );
    if (column?.isOverWipLimit) {
      this.announcer.announce(
        `Warning: ${toName} column is over its WIP limit, ${column.itemCount} items with a limit of ${column.wipLimit}.`,
        'assertive',
      );
    }
    return true;
  }

  private async onItemChanged(item: WorkItem, action: 'created' | 'updated' | 'commented'): Promise<void> {
    if (action === 'created') this.announcer.announce(`Created work item ${item.id}: ${item.title}.`);
    if (action === 'updated') this.announcer.announce(`Saved work item ${item.id}.`);
    // Created in, or moved to, another product (1.30.0): it leaves this board, so say where it went.
    if (action !== 'commented' && item.product && this.product && item.product !== this.product) {
      const product = item.product;
      const message = action === 'created'
        ? `Work item ${item.id} was created on the ${product} board.`
        : `Work item ${item.id} moved to the ${product} board.`;
      this.productSwitcher.say(message, { label: `Go to ${product}`, run: () => void this.switchProduct(product) });
      this.announcer.announce(message);
    }
    // Search results follow the change too (e.g. a deleted comment no longer matches).
    if (this.searchBox.terms.length > 0) void this.searchBox.searchNow();
    await this.refresh({ quiet: true, focusId: action === 'commented' ? undefined : item.id });
  }

  findItem(id: number): WorkItem | undefined {
    return this.board?.columns.flatMap((c) => c.items).find((i) => i.id === id);
  }

  private showError(err: unknown, retry?: () => void): void {
    const message = err instanceof ApiError || err instanceof Error ? err.message : 'Something went wrong.';
    this.notice.replaceChildren(
      h('span', {}, message),
      retry ? h('button', { type: 'button', class: 'btn ml-3', 'data-testid': 'retry' }, 'Retry') : '',
    );
    this.notice.querySelector('button')?.addEventListener('click', () => retry?.());
    this.notice.hidden = false;
  }

  private clearError(): void {
    this.notice.hidden = true;
    this.notice.replaceChildren();
  }
}
