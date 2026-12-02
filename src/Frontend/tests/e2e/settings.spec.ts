/**
 * Settings and the webhook (1.29.0): the admin password unlocks Settings;
 * the board then POSTs each change, signed, to the receiver set there.
 */
import { expect, test, type Page } from '@playwright/test';
import { createHmac } from 'node:crypto';
import http from 'node:http';
import type { AddressInfo } from 'node:net';
import { createViaAgent, E2E_ADMIN_PASSWORD, expectNoAxeViolations, openBoard, UI_HEADERS, uniqueTitle } from './helpers';

interface Hit {
  event: string;
  timestamp: string;
  signature: string;
  body: string;
}

/** A stand-in for the agent's receiver: records each POST and answers 200. */
async function startReceiver(): Promise<{ url: string; hits: Hit[]; close: () => Promise<void> }> {
  const hits: Hit[] = [];
  const server = http.createServer((req, res) => {
    let body = '';
    req.on('data', (chunk: Buffer) => (body += chunk.toString('utf8')));
    req.on('end', () => {
      hits.push({
        event: String(req.headers['x-qatrack-event']),
        timestamp: String(req.headers['x-qatrack-timestamp']),
        signature: String(req.headers['x-qatrack-signature']),
        body,
      });
      res.writeHead(200).end();
    });
  });
  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
  const { port } = server.address() as AddressInfo;
  return {
    url: `http://127.0.0.1:${port}/hook`,
    hits,
    close: () => new Promise((resolve) => server.close(() => resolve())),
  };
}

async function openSettings(page: Page): Promise<void> {
  await page.getByTestId('settings-button').click();
  await expect(page.getByTestId('settings-dialog')).toBeVisible();
}

async function unlock(page: Page): Promise<void> {
  await page.getByTestId('admin-password').fill(E2E_ADMIN_PASSWORD);
  await page.getByTestId('admin-unlock').click();
  await expect(page.getByTestId('webhook-url')).toBeVisible();
}

test.describe('Settings', () => {
  test('a wrong admin password is refused', async ({ page }) => {
    await openBoard(page);
    await openSettings(page);

    await page.getByTestId('admin-password').fill('not the admin password');
    await page.getByTestId('admin-unlock').click();

    await expect(page.getByTestId('admin-error')).toHaveText('That admin password is not correct.');
    await expect(page.getByTestId('webhook-url')).toHaveCount(0);
  });

  test('the webhook sends signed changes to the receiver', async ({ page, request }) => {
    const receiver = await startReceiver();
    try {
      await openBoard(page);
      await openSettings(page);
      await expectNoAxeViolations(page, 'settings (locked)');
      await unlock(page);

      // The secret is made by QATrack and shown once.
      await page.getByTestId('secret-new').click();
      const secret = await page.getByTestId('secret-value').inputValue();
      expect(secret).toMatch(/^whsec_[A-Za-z0-9_-]{43}$/);

      await page.getByTestId('webhook-url').fill(receiver.url);
      await page.getByTestId('webhook-enabled').check();
      await page.getByTestId('webhook-save').click();
      await expect(page.getByTestId('webhook-saved')).toHaveText('Saved. Sending is on.');
      await expectNoAxeViolations(page, 'settings (unlocked)');

      // A change on the board arrives, signed with the secret.
      const item = await createViaAgent(request, { title: uniqueTitle('Webhook'), type: 'Bug' });
      await expect.poll(() => receiver.hits.find((h) => h.event === 'workitem.created')).toBeTruthy();
      const hit = receiver.hits.find((h) => h.event === 'workitem.created')!;
      const sent = JSON.parse(hit.body) as { workItem: { id: number }; actor: { isAgent: boolean } };
      expect(sent.workItem.id).toBe(item.id);
      expect(sent.actor.isAgent).toBe(true);
      const expected = 'sha256=' + createHmac('sha256', secret).update(`${hit.timestamp}.${hit.body}`).digest('hex');
      expect(hit.signature).toBe(expected);

      // Send test, and the log shows both.
      await page.getByTestId('webhook-test').click();
      await expect(page.getByTestId('webhook-test-result')).toContainText('✓ The receiver answered 200');
      await page.getByTestId('deliveries-refresh').click();
      await expect(page.getByTestId('deliveries')).toContainText('Card created');
      await expect(page.getByTestId('deliveries')).toContainText('Test');

      // Closing forgets the secret; reopening shows it was made, not what it is.
      await page.getByTestId('settings-done').click();
      await openSettings(page);
      await expect(page.getByTestId('secret-status')).toContainText('can\'t be shown again');
      await expect(page.getByTestId('secret-value')).toHaveCount(0);

      // Lock: the next open asks for the password again.
      await page.getByTestId('settings-lock').click();
      await expect(page.getByTestId('settings-dialog')).toBeHidden();
      await expect(page.getByTestId('settings-button')).toBeFocused();
      await openSettings(page);
      await expect(page.getByTestId('admin-password')).toBeVisible();
    } finally {
      // Leave the shared E2E server without a webhook for the other tests.
      const admin = page.context().request;
      await admin.post('api/ui/admin/unlock', { headers: UI_HEADERS, data: { password: E2E_ADMIN_PASSWORD } });
      await admin.put('api/ui/admin/webhook', { headers: UI_HEADERS, data: { url: null, enabled: false } });
      await receiver.close();
    }
  });
});
