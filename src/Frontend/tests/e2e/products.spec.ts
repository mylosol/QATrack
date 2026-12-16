/**
 * 1.30.0: the board is split into products - ProveOut/CallOut and ReadOut - and
 * shows one at a time. The bar under the header switches between them; new
 * cards go to the product shown; a card from the other product brings its
 * board along; moving a card says where it went.
 */
import { expect, test, type Page } from '@playwright/test';
import { agentHeaders, cardLocator, createViaAgent, createViaUi, expectNoAxeViolations, getItem, openBoard, uniqueTitle } from './helpers';

const PROVEOUT = 'ProveOut/CallOut';
const READOUT = 'ReadOut';

const tab = (page: Page, slug: 'proveout-callout' | 'readout') => page.getByTestId(`product-tab-${slug}`);

test.describe('Product boards', () => {
  test('opens on ProveOut/CallOut and switches to ReadOut, where new cards go to ReadOut', async ({ page, request }) => {
    const proveOutCard = await createViaUi(request, { title: uniqueTitle('ProveOut card'), type: 'Bug' });
    expect(proveOutCard.product).toBe(PROVEOUT);

    await openBoard(page);
    await expect(tab(page, 'proveout-callout')).toHaveAttribute('aria-pressed', 'true');
    await expect(tab(page, 'readout')).toHaveAttribute('aria-pressed', 'false');
    await expect(page).toHaveTitle(`QATrack · ${PROVEOUT}`);
    await expect(cardLocator(page, proveOutCard.id)).toBeVisible();
    await expectNoAxeViolations(page, 'board with the product switcher');

    await tab(page, 'readout').click();
    await expect(tab(page, 'readout')).toHaveAttribute('aria-pressed', 'true');
    await expect(page).toHaveURL((url) => url.searchParams.get('product') === 'readout');
    await expect(page).toHaveTitle(`QATrack · ${READOUT}`);
    await expect(cardLocator(page, proveOutCard.id)).toHaveCount(0);

    // A new card on the ReadOut board is a ReadOut card.
    await page.getByTestId('new-item').click();
    const dialog = page.getByRole('dialog');
    await expect(dialog.getByTestId('dialog-product')).toHaveValue(READOUT);
    await expect(dialog.getByTestId('dialog-product-chip')).toHaveText(READOUT);
    await expectNoAxeViolations(page, 'new card on the ReadOut board');
    const title = uniqueTitle('Meter reading');
    await dialog.getByTestId('dialog-title-input').fill(title);
    await dialog.getByTestId('dialog-save').click();
    await expect(dialog).toBeHidden();
    const readOutCard = page.locator('article[data-card-id]', { hasText: title });
    await expect(readOutCard).toBeVisible();

    // The board remembers ReadOut; ProveOut/CallOut doesn't show its card.
    await page.reload();
    await expect(tab(page, 'readout')).toHaveAttribute('aria-pressed', 'true');
    await expect(readOutCard).toBeVisible();
    await tab(page, 'proveout-callout').click();
    await expect(cardLocator(page, proveOutCard.id)).toBeVisible();
    await expect(readOutCard).toHaveCount(0);
  });

  test('a link names the product, and an agent works on one product through the API', async ({ page, request }) => {
    const readOut = await createViaAgent(request, { title: uniqueTitle('Agent ReadOut card'), type: 'Bug', product: READOUT });
    expect(readOut.product).toBe(READOUT);

    const products = await request.get('api/v1/products', { headers: agentHeaders() });
    expect(((await products.json()) as Array<{ name: string }>).map((p) => p.name)).toEqual([PROVEOUT, READOUT]);
    const mine = await request.get('api/v1/workitems?product=readout', { headers: agentHeaders() });
    const items = (await mine.json()) as Array<{ id: number; product: string }>;
    expect(items.map((i) => i.id)).toContain(readOut.id);
    expect(new Set(items.map((i) => i.product))).toEqual(new Set([READOUT]));

    await page.goto('./?product=readout');
    await expect(tab(page, 'readout')).toHaveAttribute('aria-pressed', 'true');
    await expect(cardLocator(page, readOut.id)).toBeVisible();
  });

  test('going to a case from the other product shows that product’s board, and says so', async ({ page, request }) => {
    const readOut = await createViaUi(request, { title: uniqueTitle('Over on ReadOut'), type: 'Bug', product: READOUT });
    await openBoard(page);
    await expect(tab(page, 'proveout-callout')).toHaveAttribute('aria-pressed', 'true');

    const box = page.getByLabel('Go to case');
    await box.fill(String(readOut.id));
    await box.press('Enter');

    const dialog = page.getByRole('dialog');
    await expect(dialog.getByTestId('dialog-title-input')).toHaveValue(readOut.title);
    await expect(tab(page, 'readout')).toHaveAttribute('aria-pressed', 'true');
    await expect(page.getByTestId('product-status')).toContainText(`Case ${readOut.id} is in ${READOUT}`);
    await expect(dialog.getByTestId('dialog-product-chip')).toHaveText(READOUT);
  });

  test('moving a card to the other product takes it off this board and says where it went', async ({ page, request }) => {
    const card = await createViaUi(request, { title: uniqueTitle('Belongs to ReadOut'), type: 'Bug' });
    await openBoard(page);
    await cardLocator(page, card.id).getByRole('button', { name: card.title }).click();
    const dialog = page.getByRole('dialog');

    await dialog.getByTestId('dialog-product').selectOption(READOUT);
    await expect(dialog.getByTestId('dialog-product-chip')).toHaveText(READOUT);
    await dialog.getByTestId('dialog-save').click();
    await expect(dialog).toBeHidden();

    await expect(page.getByTestId('product-status')).toContainText(`Work item ${card.id} moved to the ${READOUT} board.`);
    await expect(cardLocator(page, card.id)).toHaveCount(0);
    expect((await getItem(request, card.id)).product).toBe(READOUT);
    await expectNoAxeViolations(page, 'product bar saying where a card went');

    await page.getByTestId('product-status-action').click();
    await expect(tab(page, 'readout')).toHaveAttribute('aria-pressed', 'true');
    await expect(cardLocator(page, card.id)).toBeVisible();
  });

  test('the other product’s tab counts its unread AI replies', async ({ page, request }) => {
    const card = await createViaUi(request, { title: uniqueTitle('Asked the agent'), type: 'Bug', product: READOUT });
    await request.post(`api/v1/workitems/${card.id}/comments`, { headers: agentHeaders(), data: { text: 'Fixed in 0.3.1.' } });

    await openBoard(page);
    await expect(tab(page, 'readout').getByTestId('product-unread')).toBeVisible();
    await expect(tab(page, 'proveout-callout').getByTestId('product-unread')).toHaveCount(0);
  });
});
