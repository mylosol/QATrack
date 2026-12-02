import { beforeAll, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../services/apiClient';
import type { AdminStatus, WebhookDelivery, WebhookSettings } from '../services/types';
import { describeResult, SettingsDialog } from './settingsDialog';

beforeAll(() => {
  // jsdom's <dialog> support is incomplete; a minimal stand-in is enough here.
  const proto = HTMLDialogElement.prototype as HTMLDialogElement & { showModal: () => void; close: () => void };
  if (typeof proto.showModal !== 'function' || !('open' in proto)) {
    Object.defineProperty(proto, 'open', {
      get(this: HTMLDialogElement) { return this.hasAttribute('open'); },
      configurable: true,
    });
  }
  proto.showModal = function (this: HTMLDialogElement) { this.setAttribute('open', ''); };
  proto.close = function (this: HTMLDialogElement) {
    this.removeAttribute('open');
    this.dispatchEvent(new Event('close'));
  };
});

const delivery = (over: Partial<WebhookDelivery> = {}): WebhookDelivery => ({
  id: 1, eventId: 7, eventType: 'workitem.created', workItemId: 42, attemptedAt: '2026-12-02T10:00:00Z',
  attempt: 1, statusCode: 200, error: null, durationMs: 45, succeeded: true, ...over,
});

const settings = (over: Partial<WebhookSettings> = {}): WebhookSettings => ({
  url: 'https://agent.example.com/qatrack', enabled: true, secretSet: true, secretCreatedAt: '2026-12-01T09:00:00Z',
  updatedAt: '2026-12-01T09:00:00Z', pending: 0, deliveries: [delivery()], ...over,
});

function setup(status: AdminStatus, webhook: WebhookSettings = settings()) {
  document.body.innerHTML = '<button id="open">Settings</button><dialog id="d"></dialog>';
  const api = {
    getAdminStatus: vi.fn(() => Promise.resolve(status)),
    unlockAdmin: vi.fn<(password: string) => Promise<void>>().mockResolvedValue(),
    lockAdmin: vi.fn<() => Promise<void>>().mockResolvedValue(),
    getWebhook: vi.fn(() => Promise.resolve(webhook)),
    updateWebhook: vi.fn((body: { url: string | null; enabled: boolean }) =>
      Promise.resolve({ ...webhook, url: body.url, enabled: body.enabled })),
    newWebhookSecret: vi.fn(() => Promise.resolve({ secret: 'whsec_abc123', createdAt: '2026-12-02T10:00:00Z' })),
    sendWebhookTest: vi.fn(() => Promise.resolve(delivery({ eventId: null, eventType: 'webhook.test', workItemId: null, durationMs: 80 }))),
  };
  const copy = vi.fn<(text: string) => Promise<void>>().mockResolvedValue();
  const announcer = { announce: vi.fn() };
  const dialog = document.getElementById('d') as HTMLDialogElement;
  const opener = document.getElementById('open') as HTMLButtonElement;
  const settingsDialog = new SettingsDialog({ dialog, api, announcer, opener, refreshMs: 0, copy });
  const q = <T extends HTMLElement>(id: string) => dialog.querySelector<T>(`[data-testid="${id}"]`);
  const click = (id: string) => q<HTMLButtonElement>(id)!.click();
  return { settingsDialog, api, copy, announcer, dialog, opener, q, click };
}

describe('SettingsDialog', () => {
  it('explains how to set the admin password when there is none', async () => {
    const t = setup({ passwordSet: false, unlocked: false });
    await t.settingsDialog.open();

    expect(t.dialog.open).toBe(true);
    expect(t.dialog.textContent).toContain('sudo qatrack-admin set-admin-password');
    expect(t.q('admin-password')).toBeNull();
    expect(t.api.getWebhook).not.toHaveBeenCalled();
  });

  it('asks for the admin password, then shows the webhook', async () => {
    const t = setup({ passwordSet: true, unlocked: false });
    await t.settingsDialog.open();

    const input = t.q<HTMLInputElement>('admin-password')!;
    expect(input.type).toBe('password');
    expect(t.dialog.querySelector('label[for="admin-password"]')).not.toBeNull();

    input.value = 'secret admin';
    input.form!.dispatchEvent(new Event('submit', { cancelable: true }));
    await vi.waitFor(() => expect(t.q('webhook-url')).not.toBeNull());

    expect(t.api.unlockAdmin).toHaveBeenCalledWith('secret admin');
    expect(t.q<HTMLInputElement>('webhook-url')!.value).toBe('https://agent.example.com/qatrack');
    expect(t.q<HTMLInputElement>('webhook-enabled')!.checked).toBe(true);
  });

  it('says so when the admin password is wrong', async () => {
    const t = setup({ passwordSet: true, unlocked: false });
    t.api.unlockAdmin.mockRejectedValue(new ApiError(401, { title: 'Incorrect password' }));
    await t.settingsDialog.open();

    const input = t.q<HTMLInputElement>('admin-password')!;
    input.value = 'nope';
    input.form!.dispatchEvent(new Event('submit', { cancelable: true }));
    await vi.waitFor(() => expect(t.q('admin-error')!.hidden).toBe(false));

    expect(t.q('admin-error')!.textContent).toBe('That admin password is not correct.');
    expect(input.getAttribute('aria-invalid')).toBe('true');
  });

  it('opens straight to the webhook when already unlocked, never showing the secret', async () => {
    const t = setup({ passwordSet: true, unlocked: true });
    await t.settingsDialog.open();

    expect(t.q('secret-status')!.textContent).toContain('can\'t be shown again');
    expect(t.q('secret-value')).toBeNull();
    expect(t.q('webhook-pending')!.textContent).toBe('Everything has been sent.');
    expect(t.dialog.querySelectorAll('[data-testid="delivery-row"]')).toHaveLength(1);
    expect(t.q('deliveries')!.textContent).toContain('Card created');
    expect(t.q('deliveries')!.textContent).toContain('#42');
  });

  it('saves the address and on/off', async () => {
    const t = setup({ passwordSet: true, unlocked: true }, settings({ url: null, enabled: false }));
    await t.settingsDialog.open();

    t.q<HTMLInputElement>('webhook-url')!.value = '  https://hooks.example.com/x ';
    t.q<HTMLInputElement>('webhook-enabled')!.checked = true;
    t.click('webhook-save');
    await vi.waitFor(() => expect(t.q('webhook-saved')!.textContent).toBe('Saved. Sending is on.'));

    expect(t.api.updateWebhook).toHaveBeenCalledWith({ url: 'https://hooks.example.com/x', enabled: true });
  });

  it('shows why an address was refused', async () => {
    const t = setup({ passwordSet: true, unlocked: true });
    t.api.updateWebhook.mockRejectedValue(new ApiError(400, { errors: { Url: ['The address must start with https://.'] } }));
    await t.settingsDialog.open();

    t.click('webhook-save');
    await vi.waitFor(() => expect(t.q('webhook-error')!.hidden).toBe(false));

    expect(t.q('webhook-error')!.textContent).toContain('must start with https://');
    expect(t.q('webhook-url')!.getAttribute('aria-invalid')).toBe('true');
  });

  it('makes the first secret at once and shows it once, with Copy', async () => {
    const t = setup({ passwordSet: true, unlocked: true }, settings({ secretSet: false, secretCreatedAt: null }));
    await t.settingsDialog.open();

    t.click('secret-new');
    await vi.waitFor(() => expect(t.q('secret-value')).not.toBeNull());

    expect(t.q<HTMLInputElement>('secret-value')!.value).toBe('whsec_abc123');
    expect(t.q<HTMLInputElement>('secret-value')!.readOnly).toBe(true);
    t.click('secret-copy');
    await vi.waitFor(() => expect(t.q('secret-copied')!.textContent).toBe('Copied.'));
    expect(t.copy).toHaveBeenCalledWith('whsec_abc123');

    // Closing forgets it.
    t.settingsDialog.close();
    expect(t.dialog.textContent).not.toContain('whsec_abc123');
  });

  it('asks before replacing an existing secret', async () => {
    const t = setup({ passwordSet: true, unlocked: true });
    await t.settingsDialog.open();

    t.click('secret-new');
    expect(t.api.newWebhookSecret).not.toHaveBeenCalled();
    expect(t.q('secret-confirm')).not.toBeNull();

    t.click('secret-cancel');
    expect(t.q('secret-confirm')).toBeNull();

    t.click('secret-new');
    t.click('secret-confirm');
    await vi.waitFor(() => expect(t.q('secret-value')).not.toBeNull());
    expect(t.api.newWebhookSecret).toHaveBeenCalledOnce();
  });

  it('sends a test and reports the answer', async () => {
    const t = setup({ passwordSet: true, unlocked: true });
    await t.settingsDialog.open();

    t.click('webhook-test');
    await vi.waitFor(() => expect(t.q('webhook-test-result')!.textContent).toContain('✓'));

    expect(t.q('webhook-test-result')!.textContent).toBe('✓ The receiver answered 200 in 80 ms.');
    expect(t.api.getWebhook).toHaveBeenCalledTimes(2);
  });

  it('reports a failed test', async () => {
    const t = setup({ passwordSet: true, unlocked: true });
    t.api.sendWebhookTest.mockResolvedValue(delivery({ succeeded: false, statusCode: null, error: 'No answer in time.' }));
    await t.settingsDialog.open();

    t.click('webhook-test');
    await vi.waitFor(() => expect(t.q('webhook-test-result')!.textContent).toBe('✗ Not delivered: No answer in time.'));
  });

  it('asks for the admin password again when Settings locked themselves', async () => {
    const t = setup({ passwordSet: true, unlocked: true });
    await t.settingsDialog.open();
    t.api.sendWebhookTest.mockRejectedValue(new ApiError(401, { title: 'Admin password required' }));

    t.click('webhook-test');
    await vi.waitFor(() => expect(t.q('admin-password')).not.toBeNull());

    expect(t.dialog.textContent).toContain('locked again');
  });

  it('locks and closes, returning focus to the Settings button', async () => {
    const t = setup({ passwordSet: true, unlocked: true });
    await t.settingsDialog.open();

    t.click('settings-lock');
    await vi.waitFor(() => expect(t.dialog.open).toBe(false));

    expect(t.api.lockAdmin).toHaveBeenCalled();
    expect(document.activeElement).toBe(t.opener);
  });

  it('opens from the header button', async () => {
    const t = setup({ passwordSet: false, unlocked: false });
    t.opener.click();
    await vi.waitFor(() => expect(t.dialog.open).toBe(true));
    expect(t.dialog.getAttribute('aria-labelledby')).toBe('settings-title');
  });
});

describe('describeResult', () => {
  it('describes deliveries in plain words', () => {
    expect(describeResult(delivery())).toBe('✓ 200 in 45 ms');
    expect(describeResult(delivery({ succeeded: false, statusCode: 500, error: 'The receiver answered 500 Internal Server Error.' })))
      .toBe('✗ The receiver answered 500 Internal Server Error.');
    expect(describeResult(delivery({ succeeded: false, statusCode: 503, error: null }))).toBe('✗ Answered 503');
    expect(describeResult(delivery({ eventType: 'skipped', succeeded: false, error: 'Skipped 3 events older than 24 hours.' })))
      .toBe('Skipped 3 events older than 24 hours.');
  });
});
