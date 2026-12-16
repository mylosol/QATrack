import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { Product, ProductSummary } from '../services/types';
import {
  accentOf,
  findProduct,
  loadProduct,
  PRODUCT_STORAGE_KEY,
  productFromUrl,
  productSlug,
  ProductSwitcher,
  saveProduct,
  urlWithProduct,
} from './productSwitcher';

const products: Product[] = [
  { id: 1, name: 'ProveOut/CallOut', sortOrder: 0, programs: ['ProveOut', 'CallOut'] },
  { id: 2, name: 'ReadOut', sortOrder: 1, programs: ['ReadOut'] },
];

const summary = (name: string, unreadReplyCount: number): ProductSummary => ({
  id: name === 'ReadOut' ? 2 : 1, name, itemCount: 5, awaitingAgentCount: 0, unreadReplyCount,
});

describe('product helpers (1.30.0)', () => {
  beforeEach(() => localStorage.clear());

  it('makes a link-friendly slug of a product name', () => {
    expect(productSlug('ProveOut/CallOut')).toBe('proveout-callout');
    expect(productSlug('ReadOut')).toBe('readout');
  });

  it('finds a product by name or slug, ignoring case and spaces', () => {
    expect(findProduct(products, 'readout')?.id).toBe(2);
    expect(findProduct(products, ' ReadOut ')?.id).toBe(2);
    expect(findProduct(products, 'proveout-callout')?.id).toBe(1);
    expect(findProduct(products, 'ProveOut/CallOut')?.id).toBe(1);
    expect(findProduct(products, 'WriteOut')).toBeUndefined();
    expect(findProduct(products, null)).toBeUndefined();
    expect(findProduct(products, '  ')).toBeUndefined();
  });

  it('reads and writes the product in a board link, keeping the rest', () => {
    expect(productFromUrl('http://host/?product=readout&item=3')).toBe('readout');
    expect(productFromUrl('http://host/')).toBeNull();
    expect(urlWithProduct('http://host/?item=3', 'ProveOut/CallOut')).toBe('http://host/?item=3&product=proveout-callout');
    expect(urlWithProduct('http://host/?product=readout&item=3', null)).toBe('http://host/?item=3');
  });

  it('remembers the last product, and survives blocked storage', () => {
    saveProduct('ReadOut');
    expect(localStorage.getItem(PRODUCT_STORAGE_KEY)).toBe('ReadOut');
    expect(loadProduct()).toBe('ReadOut');
    const getItem = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => { throw new Error('blocked'); });
    expect(loadProduct()).toBeNull();
    getItem.mockRestore();
  });

  it('gives each product its own colour by its place in the list', () => {
    const names = products.map((p) => p.name);
    expect(accentOf(names, 'ProveOut/CallOut')).toBe('0');
    expect(accentOf(names, 'ReadOut')).toBe('1');
    expect(accentOf(names, 'Unknown')).toBe('0');
    expect(accentOf(names, null)).toBe('0');
  });
});

describe('ProductSwitcher (1.30.0)', () => {
  function setup() {
    document.body.innerHTML = '<nav id="bar" hidden></nav>';
    const root = document.getElementById('bar')!;
    const onSelect = vi.fn();
    const switcher = new ProductSwitcher(root, { onSelect });
    const tab = (slug: string) => root.querySelector<HTMLButtonElement>(`[data-testid="product-tab-${slug}"]`)!;
    return { root, switcher, onSelect, tab };
  }

  it('stays hidden until it knows the products', () => {
    const { root, switcher } = setup();
    expect(root.hidden).toBe(true);
    switcher.setProducts(products, 'ProveOut/CallOut');
    expect(root.hidden).toBe(false);
  });

  it('shows one tab per product, the shown one pressed, each in its colour', () => {
    const { root, switcher, tab } = setup();
    switcher.setProducts(products, 'ReadOut');

    expect(tab('proveout-callout').getAttribute('aria-pressed')).toBe('false');
    expect(tab('readout').getAttribute('aria-pressed')).toBe('true');
    expect(tab('proveout-callout').dataset.accent).toBe('0');
    expect(tab('readout').dataset.accent).toBe('1');
    // The bar's edge takes the shown product's colour.
    expect(root.dataset.accent).toBe('1');
    expect(switcher.value).toBe('ReadOut');
    expect(root.querySelector('[role="group"]')?.getAttribute('aria-labelledby')).toBe('product-label');
  });

  it('asks to switch only when another product is pressed', () => {
    const { switcher, onSelect, tab } = setup();
    switcher.setProducts(products, 'ProveOut/CallOut');

    tab('proveout-callout').click();
    expect(onSelect).not.toHaveBeenCalled();
    tab('readout').click();
    expect(onSelect).toHaveBeenCalledWith('ReadOut');
  });

  it('counts unread AI replies on the other boards only, and keeps them when given the plain list', () => {
    const { switcher, tab } = setup();
    switcher.setProducts([summary('ProveOut/CallOut', 2), summary('ReadOut', 3)], 'ProveOut/CallOut');

    expect(tab('proveout-callout').querySelector('[data-testid="product-unread"]')).toBeNull();
    expect(tab('readout').querySelector('[data-testid="product-unread"]')?.textContent).toBe('3 cards with an unread AI reply');

    switcher.setProducts(products, 'ProveOut/CallOut');
    expect(tab('readout').querySelector('[data-testid="product-unread"]')?.textContent).toContain('3');

    switcher.setProducts([summary('ProveOut/CallOut', 2), summary('ReadOut', 0)], 'ProveOut/CallOut');
    expect(tab('readout').querySelector('[data-testid="product-unread"]')).toBeNull();
  });

  it('keeps keyboard focus on the same tab when redrawn', () => {
    const { switcher, tab } = setup();
    switcher.setProducts(products, 'ProveOut/CallOut');
    tab('readout').focus();

    switcher.setProducts([summary('ProveOut/CallOut', 0), summary('ReadOut', 1)], 'ProveOut/CallOut');

    expect(document.activeElement).toBe(tab('readout'));
  });

  it('says where a card went, with a button that goes there', () => {
    const { root, switcher } = setup();
    switcher.setProducts(products, 'ProveOut/CallOut');
    const run = vi.fn();

    switcher.say('Work item 42 moved to the ReadOut board.', { label: 'Go to ReadOut', run });
    const status = root.querySelector('[data-testid="product-status"]')!;
    expect(status.getAttribute('role')).toBe('status');
    expect(status.textContent).toContain('Work item 42 moved to the ReadOut board.');

    root.querySelector<HTMLButtonElement>('[data-testid="product-status-action"]')!.click();
    expect(run).toHaveBeenCalled();
    expect(status.textContent).toBe('');
  });
});
