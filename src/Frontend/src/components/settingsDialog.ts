/**
 * Settings (1.29.0): the board's webhook, behind the admin password.
 *
 * - Opened from the header's "Settings" button. Everyone can open it; only
 *   the admin password (set on the server with
 *   `sudo qatrack-admin set-admin-password`) unlocks it, for 30 minutes.
 * - Webhook: the receiver's address and on/off, the signing secret (made by
 *   QATrack, shown ONCE with Copy; "New secret" replaces it), "Send test",
 *   and the recent deliveries, refreshed every few seconds while open.
 */
import { ApiError, BOARD_SIGN_IN_REQUIRED, type ApiClient } from '../services/apiClient';
import type { WebhookDelivery, WebhookSettings } from '../services/types';
import type { Announcer } from './announcer';
import { clear, formatDate, h } from './dom';

type SettingsApi = Pick<
  ApiClient,
  'getAdminStatus' | 'unlockAdmin' | 'lockAdmin' | 'getWebhook' | 'updateWebhook' | 'newWebhookSecret' | 'sendWebhookTest'
>;

export interface SettingsDialogOptions {
  dialog: HTMLDialogElement;
  api: SettingsApi;
  announcer?: Pick<Announcer, 'announce'>;
  /** The header button that opens Settings (focus returns to it on close). */
  opener?: HTMLButtonElement;
  /** How often the delivery log refreshes while open (ms); 0 turns it off. */
  refreshMs?: number;
  /** Clipboard writer (injectable for tests). */
  copy?: (text: string) => Promise<void>;
}

/** Plain-English names for the event types in the delivery log. */
const EVENT_LABELS: Record<string, string> = {
  'workitem.created': 'Card created',
  'workitem.moved': 'Card moved',
  'workitem.updated': 'Card edited',
  'workitem.reordered': 'Card reordered',
  'comment.added': 'Comment added',
  'comment.edited': 'Comment edited',
  'comment.deleted': 'Comment deleted',
  'file.added': 'File added',
  'file.removed': 'File removed',
  'webhook.test': 'Test',
  skipped: 'Skipped (too old)',
};

export const SETTINGS_REFRESH_MS = 5000;

export class SettingsDialog {
  private readonly dialog: HTMLDialogElement;
  private readonly api: SettingsApi;
  private body!: HTMLElement;
  private timer: ReturnType<typeof setInterval> | undefined;
  private webhook: WebhookSettings | null = null;
  private deliveriesRoot: HTMLElement | null = null;
  private pendingLine: HTMLElement | null = null;
  private secretRoot: HTMLElement | null = null;

  constructor(private readonly options: SettingsDialogOptions) {
    this.dialog = options.dialog;
    this.api = options.api;
    this.dialog.classList.add('dialog');
    this.dialog.setAttribute('aria-labelledby', 'settings-title');
    this.dialog.addEventListener('close', () => this.onClosed());
    options.opener?.addEventListener('click', () => void this.open());
    this.renderFrame();
  }

  /** Opens Settings: asks for the admin password, or shows the webhook. */
  async open(): Promise<void> {
    this.setBody(() => [h('p', { class: 'text-sm text-muted' }, 'Loading…')]);
    if (!this.dialog.open) this.dialog.showModal();
    try {
      const status = await this.api.getAdminStatus();
      if (!status.passwordSet) this.renderNotSetUp();
      else if (!status.unlocked) this.renderUnlock();
      else await this.showWebhook();
    } catch (err) {
      this.renderFailure(err);
    }
  }

  close(): void {
    if (this.dialog.open) this.dialog.close();
  }

  // ---------------------------------------------------------------------------
  // Frame and states
  // ---------------------------------------------------------------------------

  private renderFrame(): void {
    clear(this.dialog);
    this.body = h('div', { class: 'flex-1 space-y-5 overflow-y-auto px-5 py-4', 'data-testid': 'settings-body' });
    const closeButton = h('button', { type: 'button', class: 'btn', 'aria-label': 'Close settings', 'data-testid': 'settings-close' }, '✕');
    closeButton.addEventListener('click', () => this.close());
    this.dialog.appendChild(
      h(
        'div',
        { class: 'flex max-h-[85vh] flex-col' },
        h(
          'div',
          { class: 'flex items-start justify-between gap-3 border-b border-line/40 px-5 py-3' },
          h('h2', { id: 'settings-title', class: 'text-lg font-semibold' }, 'Settings'),
          closeButton,
        ),
        this.body,
      ),
    );
  }

  /**
   * Replaces what the dialog shows. Takes a builder (not built nodes) so the
   * section references it sets survive: they're reset first, then built.
   */
  private setBody(build: () => Node[] = () => []): void {
    this.stopRefresh();
    this.deliveriesRoot = null;
    this.pendingLine = null;
    this.secretRoot = null;
    clear(this.body);
    for (const child of build()) this.body.appendChild(child);
  }

  private onClosed(): void {
    this.stopRefresh();
    // Never leave a just-made secret lying in the page.
    this.setBody();
    this.options.opener?.focus();
  }

  private renderNotSetUp(): void {
    this.setBody(() => [
      h('p', { class: 'text-sm' }, 'Settings are locked until the server has an admin password.'),
      h(
        'p',
        { class: 'text-sm text-muted' },
        'On the server, run ',
        h('code', { class: 'rounded bg-column px-1 font-mono' }, 'sudo qatrack-admin set-admin-password'),
        ' and choose one. Then open Settings again.',
      ),
      this.footer(false),
    ]);
  }

  private renderUnlock(message?: string): void {
    const input = h('input', {
      type: 'password', id: 'admin-password', name: 'password', class: 'field w-full',
      autocomplete: 'current-password', required: true, maxlength: 1024, 'data-testid': 'admin-password',
    });
    const error = h('p', { role: 'alert', class: 'notice notice-error mx-0', hidden: true, 'data-testid': 'admin-error' });
    const submit = h('button', { type: 'submit', class: 'btn btn-primary', 'data-testid': 'admin-unlock' }, 'Unlock');
    const form = h(
      'form',
      { class: 'space-y-3', novalidate: true },
      h('p', { class: 'text-sm text-muted', id: 'admin-message' },
        message ?? 'Only the board admin can change settings. Enter the admin password.'),
      error,
      h('label', { class: 'field-label', for: 'admin-password' }, 'Admin password'),
      input,
      h('div', { class: 'flex items-center gap-3' }, submit,
        h('span', { class: 'text-xs text-muted' }, 'Stays unlocked for 30 minutes after you last use it.')),
    );
    input.setAttribute('aria-describedby', 'admin-message');
    form.addEventListener('submit', (e) => {
      e.preventDefault();
      void (async () => {
        if (!input.value) {
          showError('Enter the admin password.');
          return;
        }
        submit.disabled = true;
        try {
          await this.api.unlockAdmin(input.value);
          input.value = '';
          this.options.announcer?.announce('Settings unlocked.');
          await this.showWebhook();
        } catch (err) {
          submit.disabled = false;
          showError(
            err instanceof ApiError && err.status === 401 && err.problem.title !== BOARD_SIGN_IN_REQUIRED
              ? 'That admin password is not correct.'
              : messageOf(err),
          );
          input.select();
          input.focus();
        }
      })();
    });
    const showError = (text: string) => {
      error.textContent = text;
      error.hidden = false;
      input.setAttribute('aria-invalid', 'true');
    };
    this.setBody(() => [form]);
    input.focus();
  }

  private renderFailure(err: unknown): void {
    this.setBody(() => [h('p', { role: 'alert', class: 'notice notice-error mx-0' }, messageOf(err)), this.footer(false)]);
  }

  /** Settings locked again (30 minutes unused) while open. */
  private handle(err: unknown): boolean {
    if (err instanceof ApiError && err.status === 401 && err.problem.title !== BOARD_SIGN_IN_REQUIRED) {
      this.renderUnlock('Settings locked again after 30 minutes unused. Enter the admin password to continue.');
      return true;
    }
    return false;
  }

  // ---------------------------------------------------------------------------
  // Webhook
  // ---------------------------------------------------------------------------

  private async showWebhook(): Promise<void> {
    try {
      this.webhook = await this.api.getWebhook();
    } catch (err) {
      if (!this.handle(err)) this.renderFailure(err);
      return;
    }
    this.renderWebhook(this.webhook);
  }

  private renderWebhook(settings: WebhookSettings): void {
    this.setBody(() => [
      this.renderAddress(settings),
      this.renderSecret(settings),
      this.renderTest(),
      this.renderDeliveries(settings),
      this.footer(true),
    ]);
    this.startRefresh();
  }

  private section(id: string, title: string, ...children: Node[]): HTMLElement {
    return h('section', { class: 'space-y-2', 'aria-labelledby': id },
      h('h3', { id, class: 'text-base font-semibold' }, title), ...children);
  }

  private renderAddress(settings: WebhookSettings): HTMLElement {
    const url = h('input', {
      type: 'url', id: 'webhook-url', class: 'field w-full', maxlength: 2048, inputmode: 'url', spellcheck: 'false',
      placeholder: 'https://agent.example.com/qatrack', 'data-testid': 'webhook-url',
    });
    url.value = settings.url ?? '';
    const enabled = h('input', { type: 'checkbox', id: 'webhook-enabled', 'data-testid': 'webhook-enabled' });
    enabled.checked = settings.enabled;
    const error = h('p', { role: 'alert', class: 'notice notice-error mx-0', hidden: true, 'data-testid': 'webhook-error' });
    const status = h('span', { role: 'status', class: 'text-sm text-muted', 'data-testid': 'webhook-saved' });
    const save = h('button', { type: 'submit', class: 'btn btn-primary', 'data-testid': 'webhook-save' }, 'Save');
    this.pendingLine = h('p', { class: 'text-sm text-muted', 'data-testid': 'webhook-pending' });
    this.renderPending(settings);

    const form = h(
      'form',
      { class: 'space-y-3', novalidate: true },
      error,
      h('label', { class: 'field-label', for: 'webhook-url' }, 'Receiver address (https)'),
      url,
      h('label', { class: 'flex items-center gap-2 text-sm', for: 'webhook-enabled' }, enabled, 'Send events to this address'),
      h('div', { class: 'flex flex-wrap items-center gap-3' }, save, status),
    );
    form.addEventListener('submit', (e) => {
      e.preventDefault();
      void (async () => {
        save.disabled = true;
        error.hidden = true;
        url.removeAttribute('aria-invalid');
        status.textContent = '';
        try {
          this.webhook = await this.api.updateWebhook({ url: url.value.trim() || null, enabled: enabled.checked });
          url.value = this.webhook.url ?? '';
          enabled.checked = this.webhook.enabled;
          status.textContent = this.webhook.enabled ? 'Saved. Sending is on.' : 'Saved. Sending is off.';
          this.renderPending(this.webhook);
          this.renderLog(this.webhook.deliveries);
        } catch (err) {
          if (this.handle(err)) return;
          error.textContent = messageOf(err);
          error.hidden = false;
          url.setAttribute('aria-invalid', 'true');
          url.focus();
        } finally {
          save.disabled = false;
        }
      })();
    });

    return this.section(
      'webhook-heading',
      'Webhook',
      h('p', { class: 'text-sm text-muted' },
        'QATrack sends every change on the board to this address as it happens: cards created, moved and edited, ' +
        'comments and files. Each message says who made the change and whether it was a person or an agent key. ' +
        'If the receiver is off, agents catch up with GET /api/v1/events.'),
      form,
      this.pendingLine,
    );
  }

  private renderPending(settings: WebhookSettings): void {
    if (!this.pendingLine) return;
    const n = settings.pending;
    this.pendingLine.textContent = !settings.url
      ? 'No address yet.'
      : n === 0
        ? 'Everything has been sent.'
        : `${n} change${n === 1 ? '' : 's'} waiting to be sent${settings.enabled ? '' : ' (sending is off)'}.`;
  }

  private renderSecret(settings: WebhookSettings): HTMLElement {
    this.secretRoot = h('div', { class: 'space-y-2', 'data-testid': 'secret' });
    this.renderSecretState(settings);
    return this.section(
      'secret-heading',
      'Signing secret',
      h('p', { class: 'text-sm text-muted' },
        'Every message is signed with this secret (X-QATrack-Signature, HMAC-SHA256 of the timestamp and body), ' +
        'so the receiver can check it really came from QATrack. QATrack makes it and shows it once.'),
      this.secretRoot,
    );
  }

  private renderSecretState(settings: WebhookSettings, confirming = false): void {
    const root = this.secretRoot;
    if (!root) return;
    clear(root);
    root.appendChild(
      h('p', { class: 'text-sm', 'data-testid': 'secret-status' },
        settings.secretSet && settings.secretCreatedAt
          ? `Made ${formatDate(settings.secretCreatedAt)}. It can't be shown again; make a new one if it's lost.`
          : 'No secret yet. Make one, then give it to the receiver.'),
    );

    if (confirming) {
      const replace = h('button', { type: 'button', class: 'btn btn-danger', 'data-testid': 'secret-confirm' }, 'Make a new secret');
      const cancel = h('button', { type: 'button', class: 'btn', 'data-testid': 'secret-cancel' }, 'Cancel');
      replace.addEventListener('click', () => void this.makeSecret(replace));
      cancel.addEventListener('click', () => this.renderSecretState(settings));
      root.appendChild(
        h('div', { class: 'space-y-2 rounded border border-line p-3', role: 'group', 'aria-labelledby': 'secret-confirm-text' },
          h('p', { id: 'secret-confirm-text', class: 'text-sm' },
            'The current secret stops working at once: the receiver will refuse messages until it has the new one.'),
          h('div', { class: 'flex gap-2' }, replace, cancel)),
      );
      replace.focus();
      return;
    }

    const make = h('button', { type: 'button', class: 'btn', 'data-testid': 'secret-new' },
      settings.secretSet ? 'New secret…' : 'Make secret');
    make.addEventListener('click', () =>
      settings.secretSet ? this.renderSecretState(settings, true) : void this.makeSecret(make));
    root.appendChild(make);
  }

  private async makeSecret(button: HTMLButtonElement): Promise<void> {
    button.disabled = true;
    try {
      const made = await this.api.newWebhookSecret();
      if (this.webhook) {
        this.webhook = { ...this.webhook, secretSet: true, secretCreatedAt: made.createdAt };
        this.renderSecretState(this.webhook);
      }
      this.showNewSecret(made.secret);
    } catch (err) {
      if (this.handle(err)) return;
      button.disabled = false;
      this.secretRoot?.appendChild(h('p', { role: 'alert', class: 'notice notice-error mx-0' }, messageOf(err)));
    }
  }

  private showNewSecret(secret: string): void {
    const value = h('input', {
      type: 'text', id: 'secret-value', class: 'field w-full font-mono', readonly: true, spellcheck: 'false',
      autocomplete: 'off', 'data-testid': 'secret-value',
    });
    value.value = secret;
    const copy = h('button', { type: 'button', class: 'btn', 'data-testid': 'secret-copy' }, 'Copy');
    const copied = h('span', { role: 'status', class: 'text-sm text-muted', 'data-testid': 'secret-copied' });
    copy.addEventListener('click', () => {
      void (async () => {
        try {
          await (this.options.copy ?? ((text: string) => navigator.clipboard.writeText(text)))(secret);
          copied.textContent = 'Copied.';
        } catch {
          value.select();
          copied.textContent = 'Selected: press Ctrl+C to copy.';
        }
      })();
    });
    this.secretRoot?.appendChild(
      h('div', { class: 'space-y-2 rounded border-2 border-primary p-3', 'data-testid': 'secret-shown' },
        h('label', { class: 'field-label', for: 'secret-value' }, 'New secret: copy it now, it won\'t be shown again'),
        h('div', { class: 'flex gap-2' }, value, copy),
        copied,
        h('p', { class: 'text-xs text-muted' }, 'Put it in the receiver\'s settings. The old secret no longer works.')),
    );
    this.options.announcer?.announce('New secret made. Copy it now; it won\'t be shown again.');
    value.focus();
    value.select();
  }

  private renderTest(): HTMLElement {
    const send = h('button', { type: 'button', class: 'btn', 'data-testid': 'webhook-test' }, 'Send test');
    const result = h('p', { role: 'status', class: 'text-sm', 'data-testid': 'webhook-test-result' });
    send.addEventListener('click', () => {
      void (async () => {
        send.disabled = true;
        result.textContent = 'Sending…';
        try {
          const delivery = await this.api.sendWebhookTest();
          result.textContent = delivery.succeeded
            ? `✓ The receiver answered ${delivery.statusCode} in ${delivery.durationMs} ms.`
            : `✗ Not delivered: ${delivery.error ?? `the receiver answered ${delivery.statusCode}`}`;
          await this.refreshLog();
        } catch (err) {
          if (this.handle(err)) return;
          result.textContent = `✗ ${messageOf(err)}`;
        } finally {
          send.disabled = false;
        }
      })();
    });
    return this.section(
      'test-heading',
      'Test',
      h('p', { class: 'text-sm text-muted' },
        'Sends a "webhook.test" message to the saved address now, even while sending is off.'),
      h('div', { class: 'flex flex-wrap items-center gap-3' }, send, result),
    );
  }

  private renderDeliveries(settings: WebhookSettings): HTMLElement {
    this.deliveriesRoot = h('div', { class: 'overflow-x-auto', 'data-testid': 'deliveries' });
    this.renderLog(settings.deliveries);
    const refresh = h('button', { type: 'button', class: 'btn', 'data-testid': 'deliveries-refresh' }, 'Refresh');
    refresh.addEventListener('click', () => void this.refreshLog());
    return this.section(
      'deliveries-heading',
      'Recent deliveries',
      h('div', { class: 'flex items-center justify-between gap-3' },
        h('p', { class: 'text-sm text-muted' },
          'Newest first. A message without a 2xx answer is tried again after 10 s, 30 s, 1 min, 5 min, then every 15 min.'),
        refresh),
      this.deliveriesRoot,
    );
  }

  private renderLog(deliveries: WebhookDelivery[]): void {
    const root = this.deliveriesRoot;
    if (!root) return;
    clear(root);
    if (deliveries.length === 0) {
      root.appendChild(h('p', { class: 'text-sm text-muted' }, 'Nothing sent yet.'));
      return;
    }
    const cell = 'border-b border-line/40 px-2 py-1 align-top';
    root.appendChild(
      h(
        'table',
        { class: 'w-full border-collapse text-left text-sm' },
        h('caption', { class: 'sr-only' }, 'Recent webhook deliveries, newest first'),
        h('thead', {}, h('tr', {},
          ...['Time', 'Change', 'Card', 'Result'].map((t) => h('th', { scope: 'col', class: `${cell} font-semibold` }, t)))),
        h('tbody', {}, ...deliveries.map((d) => h('tr', { 'data-testid': 'delivery-row' },
          h('td', { class: `${cell} whitespace-nowrap` }, formatDate(d.attemptedAt)),
          h('td', { class: cell }, EVENT_LABELS[d.eventType] ?? d.eventType,
            d.attempt > 1 ? h('span', { class: 'text-muted' }, ` (try ${d.attempt})`) : null),
          h('td', { class: cell }, d.workItemId ? `#${d.workItemId}` : '—'),
          h('td', { class: cell }, describeResult(d)),
        ))),
      ),
    );
  }

  private async refreshLog(): Promise<void> {
    try {
      const latest = await this.api.getWebhook();
      this.webhook = latest;
      this.renderPending(latest);
      this.renderLog(latest.deliveries);
    } catch (err) {
      this.handle(err);
    }
  }

  private startRefresh(): void {
    this.stopRefresh();
    const every = this.options.refreshMs ?? SETTINGS_REFRESH_MS;
    if (every > 0) this.timer = setInterval(() => void this.refreshLog(), every);
  }

  private stopRefresh(): void {
    if (this.timer !== undefined) clearInterval(this.timer);
    this.timer = undefined;
  }

  private footer(unlocked: boolean): HTMLElement {
    const close = h('button', { type: 'button', class: 'btn', 'data-testid': 'settings-done' }, 'Close');
    close.addEventListener('click', () => this.close());
    const lock = unlocked ? h('button', { type: 'button', class: 'btn', 'data-testid': 'settings-lock' }, 'Lock settings') : null;
    lock?.addEventListener('click', () => {
      void (async () => {
        try {
          await this.api.lockAdmin();
        } finally {
          this.options.announcer?.announce('Settings locked.');
          this.close();
        }
      })();
    });
    return h('div', { class: 'flex justify-end gap-2 border-t border-line/40 pt-4' }, lock, close);
  }
}

/** "✓ 200 in 45 ms" or "✗ <why>". */
export function describeResult(d: WebhookDelivery): string {
  if (d.succeeded) return `✓ ${d.statusCode ?? ''} in ${d.durationMs} ms`.replace('  ', ' ');
  if (d.eventType === 'skipped') return d.error ?? 'Skipped.';
  return `✗ ${d.error ?? (d.statusCode ? `Answered ${d.statusCode}` : 'Not delivered')}`;
}

function messageOf(err: unknown): string {
  return err instanceof Error ? err.message : 'Something went wrong. Try again.';
}
