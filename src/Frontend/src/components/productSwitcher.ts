/**
 * Product switcher (1.30.0). The board is split into products - ProveOut/CallOut
 * and ReadOut - and shows one at a time. This bar under the header says which
 * product's board you are on, in that product's colour, and switches between
 * them. A tab shows how many of its cards have an AI reply nobody has read, so
 * nothing on the other board is missed. Next to the tabs it says where a card
 * went when it moved to, or was opened in, another product.
 */
import type { Product, ProductSummary } from '../services/types';
import { clear, h } from './dom';

/** Where the last product shown is remembered (per browser). */
export const PRODUCT_STORAGE_KEY = 'qatrack_product';

/** Query parameter naming the product in a board link: /?product=readout. */
export const PRODUCT_PARAM = 'product';

/** Product colours defined in tokens.css (--product-0, --product-1...). */
export const ACCENT_COUNT = 2;

/** URL form of a product name: "ProveOut/CallOut" becomes "proveout-callout". */
export function productSlug(name: string): string {
  return name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '');
}

/** The product a link or a remembered value names, by slug or name, ignoring case. */
export function findProduct<T extends { name: string }>(products: readonly T[], value: string | null | undefined): T | undefined {
  const wanted = value?.trim();
  if (!wanted) return undefined;
  const slug = productSlug(wanted);
  return products.find((p) => p.name.toLowerCase() === wanted.toLowerCase() || productSlug(p.name) === slug);
}

/** The product named in a board link, or null. */
export function productFromUrl(href: string): string | null {
  return new URL(href).searchParams.get(PRODUCT_PARAM);
}

/** The same link naming the product (or none). */
export function urlWithProduct(href: string, name: string | null): string {
  const url = new URL(href);
  if (name) url.searchParams.set(PRODUCT_PARAM, productSlug(name));
  else url.searchParams.delete(PRODUCT_PARAM);
  return url.toString();
}

/** The product this browser showed last; storage may be unavailable (private mode). */
export function loadProduct(): string | null {
  try {
    return window.localStorage.getItem(PRODUCT_STORAGE_KEY);
  } catch {
    return null;
  }
}

export function saveProduct(name: string): void {
  try {
    window.localStorage.setItem(PRODUCT_STORAGE_KEY, name);
  } catch {
    // Non-fatal: the first product is shown next time.
  }
}

/** A product's colour: its place in the list (the first product's colour, the second's...). */
export function accentOf(names: readonly string[], name: string | null | undefined): string {
  const index = name ? names.indexOf(name) : -1;
  return String(Math.max(0, index) % ACCENT_COUNT);
}

export interface ProductSwitcherHandlers {
  /** A product's tab was pressed (not the one already shown). */
  onSelect(name: string): void;
}

interface Tab {
  name: string;
  /** Its cards with an AI reply nobody has read yet. */
  unread: number;
}

export class ProductSwitcher {
  private tabs: Tab[] = [];
  private current: string | null = null;
  private readonly group: HTMLElement;
  private readonly status: HTMLElement;
  private readonly heading: HTMLElement;

  constructor(private readonly root: HTMLElement, private readonly handlers: ProductSwitcherHandlers) {
    this.heading = h('span', { id: 'product-label', class: 'product-label' }, 'Product');
    this.group = h('div', { class: 'product-tabs', role: 'group', 'aria-labelledby': 'product-label', 'data-testid': 'product-tabs' });
    this.status = h('div', { class: 'product-status', role: 'status', 'data-testid': 'product-status' });
    root.classList.add('product-bar');
    root.hidden = true;
    clear(root);
    root.append(this.heading, this.group, this.status);
  }

  /** The product shown, or null before the products are known. */
  get value(): string | null {
    return this.current;
  }

  /** The products, in order. */
  get names(): string[] {
    return this.tabs.map((t) => t.name);
  }

  /**
   * Shows these products with `current` selected. Board summaries carry each
   * product's counts; a plain product list keeps the counts already shown.
   */
  setProducts(products: ReadonlyArray<Product | ProductSummary>, current: string | null): void {
    const known = new Map(this.tabs.map((t) => [t.name, t.unread]));
    this.tabs = products.map((p) => ({
      name: p.name,
      unread: 'unreadReplyCount' in p ? p.unreadReplyCount : (known.get(p.name) ?? 0),
    }));
    this.current = current;
    this.render();
  }

  /** Says something next to the tabs, optionally with a button (e.g. "Go to ReadOut"). */
  say(message: string, action?: { label: string; run(): void }): void {
    const button = action
      ? h('button', { type: 'button', class: 'btn py-0.5 text-xs', 'data-testid': 'product-status-action' }, action.label)
      : null;
    button?.addEventListener('click', () => {
      this.clearMessage();
      action?.run();
    });
    this.status.replaceChildren(h('span', {}, message), ...(button ? [button] : []));
  }

  clearMessage(): void {
    this.status.replaceChildren();
  }

  private render(): void {
    this.root.hidden = this.tabs.length === 0;
    this.root.dataset.accent = accentOf(this.names, this.current);
    // Rebuilt on every board refresh: keep keyboard focus on the same tab.
    const active = document.activeElement;
    const focused = active instanceof HTMLElement && this.group.contains(active) ? active.dataset.product : undefined;
    this.group.replaceChildren(...this.tabs.map((tab) => this.renderTab(tab)));
    if (focused) {
      [...this.group.querySelectorAll<HTMLElement>('button')].find((b) => b.dataset.product === focused)?.focus();
    }
  }

  private renderTab(tab: Tab): HTMLButtonElement {
    const selected = tab.name === this.current;
    const unread = !selected && tab.unread > 0
      ? h('span', { class: 'product-badge', 'data-testid': 'product-unread' },
          String(tab.unread),
          h('span', { class: 'sr-only' }, ` card${tab.unread === 1 ? '' : 's'} with an unread AI reply`))
      : null;
    const button = h('button', {
      type: 'button',
      class: 'product-tab',
      'aria-pressed': String(selected),
      'data-accent': accentOf(this.names, tab.name),
      'data-product': tab.name,
      'data-testid': `product-tab-${productSlug(tab.name)}`,
      title: selected ? `You are on the ${tab.name} board` : `Show the ${tab.name} board`,
    }, tab.name, unread);
    button.addEventListener('click', () => {
      if (tab.name !== this.current) this.handlers.onSelect(tab.name);
    });
    return button;
  }
}
